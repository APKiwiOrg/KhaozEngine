#include "abi/abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "khaoz/khaoz_producers.h"
#include "producer_lease.hpp"
#include "producer_results.hpp"
#include "tile_interiors.hpp"

#include <cmath>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <span>
#include <string>
#include <utility>
#include <vector>

namespace {

namespace tiles = khaoz::worlddata::tiles;
using namespace khaoz::render::producers;

constexpr std::int32_t max_cells = 4096;

/// The interiors of one world with the mesh names that the host reads for them.
struct collected_interiors final : producer_result {
    std::shared_ptr<const tiles::world_interiors> interiors;
    roof_mesh_names names;
    std::vector<khaoz_producers_text_range> ranges;
    std::u16string text;
};

struct field_rows final : producer_result {
    std::unique_ptr<std::uint8_t[]> texels;
    std::vector<khaoz_producers_interior_issue> issues;
    std::u16string text;
};

const char* reason_of(tiles::region_read_refusal_reason reason) noexcept {
    using enum tiles::region_read_refusal_reason;
    switch (reason) {
    case WrongFamily:
        return "Tile interiors: the version holds no tile world";
    case WrongLineage:
        return "Tile interiors: the version belongs to another world";
    case IncompleteCoverage:
        return "Tile interiors: the version is incomplete";
    case WrongCatalog:
        return "Tile interiors: the version has another catalog";
    case ManagedOnlyInputs:
        return "Tile interiors: the world requires the managed collector";
    case ReentrantRead:
        return "Tile interiors: re-entrant read";
    default:
        break;
    }
    return "Tile interiors: the world could not be read";
}

khaoz_status refused(khaoz_status status, const tiles::region_read_refusal& refusal) noexcept {
    if (refusal.reason != tiles::region_read_refusal_reason::None)
        khaoz::abi::set_last_error(reason_of(refusal.reason));
    return status;
}

bool current(const khaoz_tiles_read_context& context) noexcept {
    return context.byte_size == sizeof(context) && context.abi_version == khaoz_native_abi_version();
}

/// The rows of the whole world from a share of the leased version. The cache lives for the call.
khaoz_status read_interiors(khaoz_worldstore_token lease, const khaoz_tiles_read_context& context,
                            std::shared_ptr<const tiles::world_interiors>& interiors) {
    khaoz::worlddata::version_lease version;
    if (const auto status = take_lease(lease, version); status != KHAOZ_OK)
        return status;
    tiles::tile_product_cache cache;
    tiles::region_read_refusal refusal{};
    const auto status = tiles::read_world_interiors(
        cache, version, {context.expected_lineage, context.expected_binding}, interiors, refusal);
    return status == KHAOZ_OK ? status : refused(status, refusal);
}

khaoz_status read_state(khaoz_worldstore_token lease, const khaoz_tiles_read_context& context,
                        khaoz_producers_interiors_state& state) {
    khaoz::worlddata::version_lease version;
    if (const auto status = take_lease(lease, version); status != KHAOZ_OK)
        return status;
    std::uint64_t generation = 0;
    tiles::region_read_refusal refusal{};
    const auto status = tiles::read_world_interiors_generation(
        version, {context.expected_lineage, context.expected_binding}, generation, refusal);
    if (status == KHAOZ_OK) {
        state = {generation, 0, 0};
        return KHAOZ_OK;
    }
    // Not a refusal of the call. The host drops its field and says so once.
    if (refusal.reason == tiles::region_read_refusal_reason::ManagedOnlyInputs) {
        state = {0, KHAOZ_PRODUCERS_INTERIORS_MANAGED_ONLY, 0};
        return KHAOZ_OK;
    }
    return refused(status, refusal);
}

khaoz_status collect(khaoz_worldstore_token lease, const khaoz_tiles_read_context& context,
                     khaoz_producers_interior_meshes_result& result) {
    const auto rows = std::make_shared<collected_interiors>();
    if (const auto status = read_interiors(lease, context, rows->interiors); status != KHAOZ_OK)
        return status;
    rows->names = name_roof_meshes(*rows->interiors);
    rows->ranges.reserve(rows->names.names.size());
    for (const auto& name : rows->names.names) {
        rows->ranges.push_back(
            {static_cast<std::uint32_t>(rows->text.size()), static_cast<std::uint32_t>(name.size())});
        rows->text += name;
    }

    khaoz_producers_interior_meshes_result made{};
    made.names = rows_of<khaoz_producers_text_range>(rows->ranges);
    made.text = rows_of<std::uint16_t>(rows->text);
    made.name_count = static_cast<std::uint32_t>(rows->ranges.size());
    made.text_count = static_cast<std::uint32_t>(rows->text.size());
    if (const auto status = keep_result(rows, made.token); status != KHAOZ_OK)
        return status;
    result = made;
    return KHAOZ_OK;
}

bool valid_window(const khaoz_producers_tile_interiors_desc& desc) noexcept {
    if (!std::isfinite(desc.window_min_x) || !std::isfinite(desc.window_min_z) || !std::isfinite(desc.cell_metres) ||
        !(desc.cell_metres > 0.0F) || desc.cells < 1 || desc.cells > max_cells)
        return false;
    const float extent = desc.cell_metres * static_cast<float>(desc.cells);
    const float max_x = desc.window_min_x + extent, max_z = desc.window_min_z + extent;
    return std::isfinite(extent) && std::isfinite(max_x) && std::isfinite(max_z) && max_x > desc.window_min_x &&
           max_z > desc.window_min_z;
}

bool valid_geometry(const khaoz_producers_tile_interiors_desc& desc) noexcept {
    if ((desc.mesh_count != 0 && !desc.meshes) || (desc.position_count != 0 && !desc.positions) ||
        (desc.index_count != 0 && !desc.indices))
        return false;
    for (const auto& mesh : std::span(desc.meshes, desc.mesh_count))
        if (std::uint64_t{mesh.first_position} + mesh.position_count > desc.position_count ||
            std::uint64_t{mesh.first_index} + mesh.index_count > desc.index_count)
            return false;
    return true;
}

khaoz_status build(const khaoz::fp::FpScope& scope, khaoz_producers_token token,
                   const khaoz_producers_tile_interiors_desc& desc, khaoz_producers_tile_interiors_result& result) {
    std::shared_ptr<const producer_result> found;
    if (const auto status = find_result(token, found); status != KHAOZ_OK)
        return status;
    const auto collected = std::dynamic_pointer_cast<const collected_interiors>(found);
    if (!collected) {
        khaoz::abi::set_last_error("Tile interiors: the token belongs to another producer");
        return KHAOZ_ERROR_WRONG_KIND;
    }
    const auto& names = collected->names;
    if (names.names.size() != desc.mesh_count) {
        khaoz::abi::set_last_error("Tile interiors: the call needs one mesh for each mesh name of the world");
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    }
    std::vector<host_mesh> meshes;
    meshes.reserve(desc.mesh_count);
    for (const auto& mesh : std::span(desc.meshes, desc.mesh_count)) {
        host_mesh given;
        given.positions.reserve(mesh.position_count);
        for (std::size_t i = 0; i < mesh.position_count; ++i) {
            const float* at = desc.positions + (std::size_t{mesh.first_position} + i) * 3;
            given.positions.push_back({at[0], at[1], at[2]});
        }
        if (mesh.index_count != 0)
            given.indices = std::span(desc.indices + mesh.first_index, mesh.index_count);
        meshes.push_back(std::move(given));
    }

    const interior_window window{desc.window_min_x, desc.window_min_z, desc.cell_metres, desc.cells};
    interior_plan plan;
    if (!plan_interiors(scope, *collected->interiors, names, meshes, window, desc.fused_transforms != 0, plan)) {
        khaoz::abi::set_last_error("Tile interiors: the heights of the world have no encoding");
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    }
    const auto cells = static_cast<std::size_t>(desc.cells);
    const std::size_t bytes = cells * cells * 4;
    const auto rows = std::make_shared<field_rows>();
    // The raster clears them.
    rows->texels = std::make_unique_for_overwrite<std::uint8_t[]>(bytes);
    const auto counts = raster_interiors(scope, window, plan.encoding, plan.rooms, plan.room_roofs, plan.roofs,
                                         std::span(rows->texels.get(), bytes));
    rows->issues = std::move(plan.issues);
    rows->text = std::move(plan.text);

    khaoz_producers_tile_interiors_result made{};
    made.texels = rows->texels.get();
    made.issues = rows_of<khaoz_producers_interior_issue>(rows->issues);
    made.text = rows_of<std::uint16_t>(rows->text);
    made.texel_bytes = static_cast<std::uint32_t>(bytes);
    made.issue_count = static_cast<std::uint32_t>(rows->issues.size());
    made.text_count = static_cast<std::uint32_t>(rows->text.size());
    made.base_y = plan.encoding.base_y;
    made.step_y = plan.encoding.step_y;
    made.merged_cells = counts.merged_cells;
    made.out_of_range_cells = counts.out_of_range_cells;
    if (const auto status = keep_result(rows, made.token); status != KHAOZ_OK)
        return status;
    result = made;
    return KHAOZ_OK;
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_producers_tile_interiors_generation(khaoz_worldstore_token lease,
                                                                  const khaoz_tiles_read_context* context,
                                                                  khaoz_producers_interiors_state* state) {
    if (!context || !state)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (!current(*context))
        return KHAOZ_ERROR_UNSUPPORTED;
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status { return read_state(lease, *context, *state); });
}

khaoz_status KHAOZ_CALL khaoz_producers_tile_interiors_meshes(khaoz_worldstore_token lease,
                                                              const khaoz_tiles_read_context* context,
                                                              khaoz_producers_interior_meshes_result* result) {
    if (!context || !result)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (!current(*context))
        return KHAOZ_ERROR_UNSUPPORTED;
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status { return collect(lease, *context, *result); });
}

khaoz_status KHAOZ_CALL khaoz_producers_tile_interiors(khaoz_producers_token interiors,
                                                       const khaoz_producers_tile_interiors_desc* desc,
                                                       khaoz_producers_tile_interiors_result* result) {
    if (!desc || !result || desc->byte_size != sizeof(*desc))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (desc->abi_version != khaoz_native_abi_version())
        return KHAOZ_ERROR_UNSUPPORTED;

    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const auto settings = *desc;
        if (!valid_window(settings) || !valid_geometry(settings))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        return build(scope, interiors, settings, *result);
    });
}
