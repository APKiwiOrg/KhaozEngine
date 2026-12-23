#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_map_io.hpp"
#include "tiles_product_io.hpp"
#include "worlddata/tiles/pathfinder.hpp"

#include <algorithm>
#include <array>
#include <cstdint>
#include <limits>
#include <memory>
#include <span>
#include <vector>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

tile_coord from_wire(const khaoz_tiles_tile_coord& tile) noexcept { return {tile.x, tile.z, tile.plane}; }

plane_tile from_wire(const khaoz_tiles_plane_tile& tile) noexcept { return {tile.x, tile.z}; }
khaoz_tiles_plane_tile to_wire(const plane_tile& tile) noexcept { return {tile.x, tile.z}; }

path_record from_wire(const khaoz_tiles_path_record& path) noexcept {
    return {path.search, path.plane, from_wire(path.start), from_wire(path.origin), from_wire(path.endpoint),
            path.side,   path.length};
}
khaoz_tiles_path_record to_wire(const path_record& path) noexcept {
    return {path.search, path.plane, to_wire(path.start), to_wire(path.origin), to_wire(path.endpoint), path.side,
            path.length, 0};
}

path_requirements from_wire(const khaoz_tiles_path_requirements& counts) noexcept {
    return {counts.distances, counts.parents, counts.queue, counts.goal_cells};
}
khaoz_tiles_path_requirements to_wire(const path_requirements& counts) noexcept {
    return {counts.distances, counts.parents, counts.queue, counts.goals};
}

khaoz_tiles_path_result to_wire(const path_result& found) noexcept {
    return {to_wire(found.path),
            found.expanded_cells,
            found.goal_index,
            found.searches,
            static_cast<std::uint8_t>(found.reached ? 1 : 0),
            {}};
}

/// The arrays that a size-matched workspace names, or none.
std::array<output_range, 4> scratch_ranges(const khaoz_tiles_path_workspace* workspace) noexcept {
    if (!sized_descriptor(workspace))
        return {};
    return {output_range(workspace->distances, workspace->distance_capacity),
            output_range(workspace->parents, workspace->parent_capacity),
            output_range(workspace->queue, workspace->queue_capacity),
            output_range(workspace->goal_cells, workspace->goal_cell_capacity)};
}

path_workspace lend(const khaoz_tiles_path_workspace& workspace) noexcept {
    return {{workspace.distances, workspace.distance_capacity},
            {workspace.parents, workspace.parent_capacity},
            {workspace.queue, workspace.queue_capacity},
            {workspace.goal_cells, workspace.goal_cell_capacity},
            from_wire(workspace.active),
            from_wire(workspace.used)};
}

/// Lends the scratch to one search. The caller's records follow it on every exit, so a search that throws leaves none.
class lent_workspace {
  public:
    explicit lent_workspace(khaoz_tiles_path_workspace& owner) noexcept
        : scratch(lend(owner)), owner_(owner), held_(scratch.active) {}
    ~lent_workspace() {
        if (scratch.active == held_)
            return;
        owner_.active = to_wire(scratch.active);
        owner_.used = to_wire(scratch.used);
    }
    lent_workspace(const lent_workspace&) = delete;
    lent_workspace& operator=(const lent_workspace&) = delete;

    path_workspace scratch;

  private:
    khaoz_tiles_path_workspace& owner_;
    path_record held_;
};

khaoz_status check_workspace(const khaoz_tiles_path_workspace* workspace) noexcept {
    if (const auto status = check_descriptor(workspace); status != KHAOZ_OK)
        return status;
    return workspace->active.reserved == 0 ? KHAOZ_OK : KHAOZ_ERROR_INVALID_ARGUMENT;
}

/// Settles what each mode leaves unused and that a goal index fits its signed 32-bit field.
khaoz_status check_request(const khaoz_tiles_path_request* request) noexcept {
    if (const auto status = check_descriptor(request); status != KHAOZ_OK)
        return status;
    const auto& goal = request->goal;
    const bool unused_is_zero = request->mode == KHAOZ_TILES_PATH_ORDERED
                                    ? goal.x == 0 && goal.z == 0 && goal.plane == 0
                                    : !request->goals && request->goal_count == 0;
    const bool valid = request->mode <= KHAOZ_TILES_PATH_ORDERED && unused_is_zero &&
                       request->goal_count <= std::uint32_t{std::numeric_limits<std::int32_t>::max()} &&
                       std::ranges::none_of(request->reserved, [](auto byte) { return byte != 0; });
    return valid ? KHAOZ_OK : KHAOZ_ERROR_INVALID_ARGUMENT;
}

std::vector<tile_coord> goal_list(const khaoz_tiles_path_request& request) {
    std::vector<tile_coord> goals;
    goals.reserve(request.goal_count);
    for (const auto& goal : std::span(request.goals, request.goal_count))
        goals.push_back(from_wire(goal));
    return goals;
}

path_request search_of(const khaoz_tiles_path_request& request, std::span<const tile_coord> goals) noexcept {
    return {request.plane,
            from_wire(request.start),
            request.mode == KHAOZ_TILES_PATH_ORDERED ? path_mode::ordered : path_mode::single,
            from_wire(request.goal),
            goals,
            request.agent_size,
            request.radius};
}

std::vector<khaoz_tiles_tile_coord> step_records(const std::vector<tile_coord>& steps) {
    std::vector<khaoz_tiles_tile_coord> records(steps.size());
    std::ranges::transform(steps, records.begin(),
                           [](const tile_coord& tile) { return khaoz_tiles_tile_coord{tile.x, tile.z, tile.plane}; });
    return records;
}
} // namespace

khaoz_status KHAOZ_CALL khaoz_tiles_find_path(khaoz_worldstore_token lease, const khaoz_tiles_read_context* context,
                                              const khaoz_tiles_path_request* request,
                                              khaoz_tiles_path_workspace* workspace,
                                              khaoz_tiles_path_requirements* required, khaoz_tiles_path_result* result,
                                              khaoz_tiles_product_outcome* outcome, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const auto listed =
            sized_descriptor(request) ? output_range(request->goals, request->goal_count) : output_range();
        const std::array inputs{output_range(context), output_range(request), listed};
        const auto [distances, parents, queue, goal_cells] = scratch_ranges(workspace);
        const std::array borrowed{output_range(workspace), distances, parents, queue, goal_cells};
        if (!clear_product_records(inputs, borrowed, required, result, outcome, refusal))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        std::shared_ptr<const version> owner;
        if (const auto status = acquire_map(lease, context, owner, *refusal); status != KHAOZ_OK || !owner)
            return status;
        if (const auto status = check_request(request); status != KHAOZ_OK)
            return status;
        if (const auto status = check_workspace(workspace); status != KHAOZ_OK)
            return status;
        product_outcome failure;
        if (!check_window(search_of(*request, {}), failure)) {
            *outcome = outcome_record(failure);
            return KHAOZ_OK;
        }

        const auto goals = goal_list(*request);
        lent_workspace lent(*workspace);
        path_requirements needed;
        path_result found;
        const auto status =
            find_path(scope, map_view(*owner), search_of(*request, goals), lent.scratch, needed, found, failure);
        *required = to_wire(needed);
        if (failure.failed())
            *outcome = outcome_record(failure);
        else if (status == KHAOZ_OK)
            *result = to_wire(found);
        return status;
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_read_path(const khaoz_tiles_path_workspace* workspace,
                                              const khaoz_tiles_path_result* result,
                                              const khaoz_tiles_path_buffers* buffers, khaoz_tiles_path_counts* counts,
                                              khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array inputs{output_range(workspace), output_range(result), output_range(buffers)};
        const auto [distances, parents, queue, goal_cells] = scratch_ranges(workspace);
        const auto destination =
            inputs.back().valid ? output_range(buffers->steps, buffers->step_capacity) : output_range();
        const std::array exclusive{distances, parents, queue, goal_cells, destination};
        if (!clear_product_records(inputs, exclusive, counts, refusal))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (const auto status = check_workspace(workspace); status != KHAOZ_OK)
            return status;
        if (buffers->reserved != 0 || result->path.reserved != 0)
            return KHAOZ_ERROR_INVALID_ARGUMENT;

        const auto scratch = lend(*workspace);
        path_result found;
        found.path = from_wire(result->path);
        // The first call bounds the length by the window before it sizes an allocation.
        auto status = read_path(scratch, found, {});
        std::vector<tile_coord> steps;
        if (status == KHAOZ_ERROR_INSUFFICIENT_CAPACITY) {
            steps.resize(found.path.length);
            status = read_path(scratch, found, steps);
        }
        if (status != KHAOZ_OK)
            return status;
        const auto records = step_records(steps);
        return copy_product(
            {{records, buffers->steps, buffers->step_capacity, {counts->steps_written, counts->steps_required}}});
    });
}
