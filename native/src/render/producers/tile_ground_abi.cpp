#include "abi/abi_guard.hpp"
#include "abi/abi_version.hpp"
#include "common/fp_scope.hpp"
#include "khaoz/khaoz_producers.h"
#include "producer_lease.hpp"
#include "tile_ground_mesher.hpp"
#include "tile_ground_source.hpp"
#include "tile_ground_streams.hpp"

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <cstring>
#include <limits>
#include <span>
#include <string>
#include <vector>

namespace {

namespace tiles = khaoz::worlddata::tiles;
using namespace khaoz::render::producers;

static_assert(sizeof(ground_mesh_vertex) == sizeof(khaoz_producers_model_vertex));
static_assert(sizeof(ground_range) == sizeof(khaoz_producers_ground_range));
static_assert(ground_range_flag::drawn == KHAOZ_PRODUCERS_RANGE_DRAWN &&
              ground_range_flag::south == KHAOZ_PRODUCERS_RANGE_SOUTH &&
              ground_range_flag::east == KHAOZ_PRODUCERS_RANGE_EAST &&
              ground_range_flag::north == KHAOZ_PRODUCERS_RANGE_NORTH &&
              ground_range_flag::west == KHAOZ_PRODUCERS_RANGE_WEST &&
              ground_range_flag::compatible == KHAOZ_PRODUCERS_RANGE_COMPATIBLE &&
              ground_range_flag::tile_shift == KHAOZ_PRODUCERS_RANGE_TILE_SHIFT);

constexpr std::uint32_t known_flags = KHAOZ_PRODUCERS_TILE_GROUND_COARSE | KHAOZ_PRODUCERS_TILE_GROUND_SMOOTH_NORMALS;

bool valid_desc(const khaoz_producers_tile_ground_desc& desc) noexcept {
    return (desc.flags & ~known_flags) == 0 && desc.reserved0 == 0 && desc.jitter_amplitude >= 0.0F &&
           desc.jitter_amplitude < 1.0F && std::isfinite(desc.feather_width_metres) &&
           desc.feather_width_metres > 0.0F && (desc.slot_count == 0 || desc.slots) &&
           desc.slot_count <= std::uint32_t{std::numeric_limits<std::uint16_t>::max()} + 1;
}

bool valid_buffers(const khaoz_producers_tile_ground_buffers& buffers) noexcept {
    const bool vertices = buffers.vertices && buffers.merged_vertices && buffers.outline_normals && buffers.indices;
    return buffers.vertex_stride == sizeof(khaoz_producers_model_vertex) &&
           buffers.range_stride == sizeof(khaoz_producers_ground_range) && (buffers.vertex_capacity == 0 || vertices) &&
           (buffers.range_capacity == 0 || buffers.ranges);
}

const char* reason_of(tiles::region_read_refusal_reason reason) noexcept {
    using enum tiles::region_read_refusal_reason;
    switch (reason) {
    case AbsentPlane:
        return "Tile ground: the plane is absent";
    case MissingTarget:
        return "Tile ground: the region is not loaded";
    case WrongFamily:
        return "Tile ground: the version holds no tile world";
    case WrongLineage:
        return "Tile ground: the version belongs to another world";
    case IncompleteCoverage:
        return "Tile ground: the version is incomplete";
    case WrongCatalog:
        return "Tile ground: the version has another catalog";
    case ManagedOnlyInputs:
        return "Tile ground: the region requires the managed mesher";
    case ReentrantRead:
        return "Tile ground: re-entrant read";
    case InvalidMask:
    case None:
        break;
    }
    return "Tile ground: the region could not be read";
}

template <class From, class To> void copy_rows(const std::vector<From>& rows, To* into) noexcept {
    static_assert(sizeof(From) == sizeof(To));
    if (!rows.empty())
        std::memcpy(into, rows.data(), rows.size() * sizeof(From));
}

khaoz_status build(const khaoz::fp::FpScope& scope, khaoz_worldstore_token lease,
                   const khaoz_producers_tile_ground_desc& desc, const khaoz_producers_tile_ground_buffers& targets,
                   khaoz_producers_tile_ground_result& result) {
    std::vector<material_slot> slots;
    slots.reserve(desc.slot_count);
    for (const auto& slot : std::span(desc.slots, desc.slot_count)) {
        if (slot.reserved0 != 0)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (!slots.empty() && slot.material <= slots.back().material) {
            khaoz::abi::set_last_error("Tile ground: the slot table has to be sorted by material");
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        }
        slots.push_back({slot.material, slot.slot});
    }

    khaoz::worlddata::version_lease version;
    if (const auto status = take_lease(lease, version); status != KHAOZ_OK)
        return status;

    // The cache lives for this call, so no channel outlives the mesh that was made from it.
    tiles::tile_product_cache cache;
    tiles::tile_region_products products;
    tiles::region_read_refusal refusal{};
    const tiles::region_read_request request{{desc.rx, desc.rz},
                                             desc.plane,
                                             tiles::tile_channel::Height | tiles::tile_channel::Ground |
                                                 tiles::tile_channel::Materials,
                                             desc.context.expected_lineage,
                                             desc.context.expected_binding};
    if (const auto status = tiles::read_region_products(cache, version, request, products, refusal);
        status != KHAOZ_OK) {
        if (refusal.reason != tiles::region_read_refusal_reason::None)
            khaoz::abi::set_last_error(reason_of(refusal.reason));
        return status;
    }

    const tile_ground_settings settings{(desc.flags & KHAOZ_PRODUCERS_TILE_GROUND_COARSE) != 0,
                                        (desc.flags & KHAOZ_PRODUCERS_TILE_GROUND_SMOOTH_NORMALS) != 0,
                                        desc.jitter_amplitude, desc.feather_width_metres, slots};
    ground_mesh mesh;
    try {
        tile_ground_source source(scope, *products.ground, *products.height, *products.materials, settings, desc.plane);
        mesh = mesh_tile_ground(scope, source);
    } catch (const missing_slot& missing) {
        const auto message = "Tile ground: the slot table has no slot for material " + std::to_string(missing.material);
        khaoz::abi::set_last_error(message.c_str());
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    }
    if (mesh.vertices.size() > static_cast<std::size_t>(std::numeric_limits<std::int32_t>::max()))
        return KHAOZ_ERROR_OUT_OF_MEMORY;
    khaoz_producers_tile_ground_result counts{static_cast<std::uint32_t>(mesh.vertices.size()), 0,
                                              static_cast<std::uint32_t>(mesh.ranges.size()), 0};
    if (counts.vertex_count > targets.vertex_capacity || counts.range_count > targets.range_capacity) {
        result = counts;
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
    }
    ground_streams streams;
    if (const auto status = prepare_ground_streams(scope, mesh.vertices, streams); status != KHAOZ_OK)
        return status;
    counts.merged_count = static_cast<std::uint32_t>(streams.vertices.size());
    copy_rows(mesh.vertices, targets.vertices);
    copy_rows(streams.vertices, targets.merged_vertices);
    if (!streams.outline_normals.empty())
        std::memcpy(targets.outline_normals, streams.outline_normals.data(),
                    streams.outline_normals.size() * sizeof(xyz));
    copy_rows(streams.indices, targets.indices);
    copy_rows(mesh.ranges, targets.ranges);
    result = counts;
    return KHAOZ_OK;
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_producers_tile_ground(khaoz_worldstore_token lease,
                                                    const khaoz_producers_tile_ground_desc* desc,
                                                    const khaoz_producers_tile_ground_buffers* buffers,
                                                    khaoz_producers_tile_ground_result* result) {
    if (!desc || !buffers || !result || desc->byte_size != sizeof(*desc))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (desc->abi_version != khaoz::current_abi_version() || desc->context.byte_size != sizeof(desc->context) ||
        desc->context.abi_version != khaoz::current_abi_version())
        return KHAOZ_ERROR_UNSUPPORTED;

    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const auto settings = *desc;
        const auto targets = *buffers;
        if (!valid_desc(settings) || !valid_buffers(targets))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        return build(scope, lease, settings, targets, *result);
    });
}
