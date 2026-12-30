#include "abi/abi_guard.hpp"
#include "abi/abi_version.hpp"
#include "common/fp_scope.hpp"
#include "khaoz/khaoz_producers.h"
#include "producer_lease.hpp"
#include "producer_results.hpp"
#include "tile_ground_mesher.hpp"
#include "tile_ground_source.hpp"
#include "tile_ground_streams.hpp"

#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <memory>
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

struct ground_rows final : producer_result {
    ground_mesh mesh;
    ground_streams streams;
};

bool valid_desc(const khaoz_producers_tile_ground_desc& desc) noexcept {
    return (desc.flags & ~known_flags) == 0 && desc.reserved0 == 0 && desc.jitter_amplitude >= 0.0F &&
           desc.jitter_amplitude < 1.0F && std::isfinite(desc.feather_width_metres) &&
           desc.feather_width_metres > 0.0F && (desc.slot_count == 0 || desc.slots) &&
           desc.slot_count <= std::uint32_t{std::numeric_limits<std::uint16_t>::max()} + 1;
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

khaoz_status build(const khaoz::fp::FpScope& scope, khaoz_worldstore_token lease,
                   const khaoz_producers_tile_ground_desc& desc, khaoz_producers_tile_ground_result& result) {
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
    const auto rows = std::make_shared<ground_rows>();
    auto& mesh = rows->mesh;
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
    auto& streams = rows->streams;
    if (const auto status = prepare_ground_streams(scope, mesh.vertices, streams); status != KHAOZ_OK)
        return status;

    khaoz_producers_tile_ground_result made{};
    made.vertices = rows_of<khaoz_producers_model_vertex>(mesh.vertices);
    made.merged_vertices = rows_of<khaoz_producers_model_vertex>(streams.vertices);
    made.outline_normals = rows_of<float>(streams.outline_normals);
    made.indices = rows_of<std::uint32_t>(streams.indices);
    made.ranges = rows_of<khaoz_producers_ground_range>(mesh.ranges);
    made.vertex_count = static_cast<std::uint32_t>(mesh.vertices.size());
    made.merged_count = static_cast<std::uint32_t>(streams.vertices.size());
    made.range_count = static_cast<std::uint32_t>(mesh.ranges.size());
    if (const auto status = keep_result(rows, made.token); status != KHAOZ_OK)
        return status;
    result = made;
    return KHAOZ_OK;
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_producers_tile_ground(khaoz_worldstore_token lease,
                                                    const khaoz_producers_tile_ground_desc* desc,
                                                    khaoz_producers_tile_ground_result* result) {
    if (!desc || !result || desc->byte_size != sizeof(*desc))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (desc->abi_version != khaoz::current_abi_version() || desc->context.byte_size != sizeof(desc->context) ||
        desc->context.abi_version != khaoz::current_abi_version())
        return KHAOZ_ERROR_UNSUPPORTED;

    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const auto settings = *desc;
        if (!valid_desc(settings))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        return build(scope, lease, settings, *result);
    });
}
