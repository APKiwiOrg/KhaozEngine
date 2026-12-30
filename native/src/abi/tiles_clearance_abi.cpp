#include "abi_version.hpp"
#include "tiles_clearance.hpp"

#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_handles.hpp"
#include "tiles_plan.hpp"
#include "tiles_product_io.hpp"
#include "worlddata/tiles/clearance_query.hpp"
#include "worlddata/tiles/clearance_result.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <utility>
#include <vector>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

clearance_result_handle_table<const owned_clearance_result> clearance_results;

using mesh_rows = std::span<const khaoz_tiles_clearance_mesh_desc>;

std::array<output_range, 2> geometry_of(const khaoz_tiles_clearance_mesh_desc& mesh) noexcept {
    return {output_range(mesh.positions, mesh.position_count), output_range(mesh.indices, mesh.index_count)};
}

bool overlaps_geometry(output_range output, mesh_rows meshes) noexcept {
    return std::ranges::any_of(meshes, [&](const auto& mesh) {
        return sized_descriptor(&mesh) && std::ranges::any_of(geometry_of(mesh), [&](output_range geometry) {
                   return output.intersects(geometry);
               });
    });
}

bool is_readable(const khaoz_tiles_clearance_mesh_desc& mesh) noexcept {
    return sized_descriptor(&mesh) && std::ranges::all_of(geometry_of(mesh), &output_range::valid);
}

bool is_clear(std::span<const std::uint8_t> reserved) noexcept {
    return std::ranges::all_of(reserved, [](std::uint8_t byte) { return byte == 0; });
}

khaoz_status check_versions(const clearance_inputs& inputs) noexcept {
    const auto current = [](const auto& row) { return row.abi_version == khaoz::current_abi_version(); };
    return current(inputs.math) && std::ranges::all_of(inputs.meshes, current) ? KHAOZ_OK : KHAOZ_ERROR_UNSUPPORTED;
}

/// Whether the rows are exactly the meshes of a plan with this many of them, in order.
bool match_plan(const clearance_inputs& inputs, std::size_t resources) noexcept {
    const auto& [math, meshes] = inputs;
    if (math.fused_steps > 1 || math.sse_inverse > 1 || !is_clear(math.reserved) || meshes.size() != resources)
        return false;
    std::uint32_t ordinal = 0;
    return std::ranges::all_of(meshes, [&](const khaoz_tiles_clearance_mesh_desc& mesh) {
        const bool fits = mesh.outcome == KHAOZ_TILES_ACQUISITION_LOADED ||
                          (mesh.outcome <= KHAOZ_TILES_ACQUISITION_ARGUMENT_FAILURE && mesh.position_count == 0 &&
                           mesh.index_count == 0);
        return mesh.ordinal == ordinal++ && fits && is_clear(mesh.reserved);
    });
}

std::vector<vec3> positions_of(const khaoz_tiles_clearance_mesh_desc& mesh) {
    std::vector<vec3> positions(mesh.position_count);
    std::ranges::transform(std::span(mesh.positions, mesh.position_count), positions.begin(),
                           [](const khaoz_tiles_vec3& point) { return vec3{point.x, point.y, point.z}; });
    return positions;
}

/// What the source gave, over the converted positions of a loaded mesh.
clearance_mesh_input input_of(const khaoz_tiles_clearance_mesh_desc& mesh, const std::vector<vec3>& positions) {
    switch (mesh.outcome) {
    case KHAOZ_TILES_ACQUISITION_MISSING:
        return acquisition_fault::missing;
    case KHAOZ_TILES_ACQUISITION_NULL_SUCCESS:
        return acquisition_fault::null_success;
    case KHAOZ_TILES_ACQUISITION_ARGUMENT_FAILURE:
        return acquisition_fault::argument_failure;
    default:
        return mesh_view{positions, std::span(mesh.indices, mesh.index_count)};
    }
}
} // namespace

khaoz_status khaoz::worlddata::tiles::check_acquired_plan(const fp::FpScope& scope,
                                                          const std::shared_ptr<const clearance_plan>& plan,
                                                          const clearance_inputs& inputs,
                                                          khaoz_worldstore_token& result) {
    if (!match_plan(inputs, plan->resources.size()))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (!has_solid_cells(*plan))
        return KHAOZ_ERROR_UNSUPPORTED;
    std::vector<std::vector<vec3>> positions;
    std::vector<clearance_mesh_input> meshes;
    positions.reserve(inputs.meshes.size());
    meshes.reserve(inputs.meshes.size());
    for (const auto& mesh : inputs.meshes)
        meshes.push_back(input_of(mesh, positions.emplace_back(positions_of(mesh))));
    const runtime_math math{inputs.math.fused_steps != 0, inputs.math.sse_inverse != 0};
    const auto found = check_clearance(scope, *plan, meshes, math);
    if (!measure_clearance_result(*plan, found).fit_records())
        return KHAOZ_ERROR_UNSUPPORTED;
    return clearance_results.insert(
        std::make_shared<const owned_clearance_result>(materialize_clearance_result(*plan, found)), result);
}

khaoz_status KHAOZ_CALL khaoz_tiles_check_clearance(khaoz_worldstore_token plan, const khaoz_tiles_clearance_math* math,
                                                    const khaoz_tiles_clearance_mesh_desc* meshes, uint32_t mesh_count,
                                                    khaoz_worldstore_token* result, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    const output_range rows(meshes, mesh_count);
    const auto listed = rows.valid ? mesh_rows(meshes, mesh_count) : mesh_rows();
    const auto overlaps_input = [&](output_range output) {
        return output.intersects(output_range(math)) || output.intersects(rows) || overlaps_geometry(output, listed);
    };
    if (!clear_disjoint_outputs(result, refusal, overlaps_input) || !sized_descriptor(math) || !rows.valid ||
        !std::ranges::all_of(listed, is_readable))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const clearance_inputs inputs{*math, listed};
        if (const auto status = check_versions(inputs); status != KHAOZ_OK)
            return status;
        std::shared_ptr<const clearance_plan> acquired;
        if (const auto status = acquire_clearance_plan(plan, acquired); status != KHAOZ_OK)
            return status;
        return check_acquired_plan(scope, acquired, inputs, *result);
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_read_clearance_issues(khaoz_worldstore_token result,
                                                          const khaoz_tiles_clearance_issue_buffers* buffers,
                                                          khaoz_tiles_clearance_issue_counts* counts,
                                                          khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array inputs{output_range(buffers)};
        std::array<output_range, 3> destinations;
        if (inputs.front().valid)
            destinations = {output_range(buffers->rows, buffers->row_capacity),
                            output_range(buffers->tags, buffers->tag_capacity),
                            output_range(buffers->text, buffers->text_capacity)};
        if (!clear_product_records(inputs, destinations, counts, refusal) || buffers->reserved != 0)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        std::shared_ptr<const owned_clearance_result> owned;
        if (const auto status = clearance_results.acquire(result, owned); status != KHAOZ_OK)
            return status;
        const auto& [issues, tags, text, failure] = *owned;
        counts->failure = failure;
        return copy_product(
            {{issues, buffers->rows, buffers->row_capacity, {counts->rows_written, counts->rows_required}},
             {tags, buffers->tags, buffers->tag_capacity, {counts->tags_written, counts->tags_required}},
             {text, buffers->text, buffers->text_capacity, {counts->text_written, counts->text_required}}});
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_release_clearance_result(khaoz_worldstore_token result) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&] { return clearance_results.erase(result); });
}
