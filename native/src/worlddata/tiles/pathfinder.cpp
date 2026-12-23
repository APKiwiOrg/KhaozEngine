#include "pathfinder.hpp"

#include "movement.hpp"

#include <algorithm>
#include <cstddef>
#include <limits>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

constexpr std::int32_t outside = -1, unvisited = -1;

std::uint64_t next_search() noexcept {
    static search_ids ids;
    return ids.take();
}

constexpr std::size_t at(std::int32_t cell) noexcept { return static_cast<std::size_t>(cell); }

plane_tile without_plane(const tile_coord& tile) noexcept { return {tile.x, tile.z}; }

/// Whether the edges of the window fit the signed 32-bit range. The far ones are exclusive.
bool fits_window(plane_tile start, std::int32_t radius) noexcept {
    const auto fits = [radius](std::int64_t centre) {
        return centre - radius >= std::numeric_limits<std::int32_t>::min() &&
               centre + radius + 1 <= std::numeric_limits<std::int32_t>::max();
    };
    return fits(start.x) && fits(start.z);
}

/// The cells of a window count by Z, then X.
std::int32_t cell_of(const path_record& window, plane_tile tile) noexcept {
    const auto x = std::int64_t{tile.x} - window.origin.x, z = std::int64_t{tile.z} - window.origin.z;
    if (x < 0 || x >= window.side || z < 0 || z >= window.side)
        return outside;
    return static_cast<std::int32_t>(z * window.side + x);
}

plane_tile tile_of(const path_record& window, std::int32_t cell) noexcept {
    return {window.origin.x + cell % window.side, window.origin.z + cell / window.side};
}

bool holds(const path_workspace& workspace, const path_requirements& sizes) noexcept {
    return workspace.distances.size() >= sizes.distances && workspace.parents.size() >= sizes.parents &&
           workspace.queue.size() >= sizes.queue && workspace.goal_cells.size() >= sizes.goals;
}

/// The discovered goal with the shortest walk, where the lowest index wins a tie.
std::int32_t winning_goal(const path_workspace& scratch) noexcept {
    std::int32_t best = -1, shortest = std::numeric_limits<std::int32_t>::max(), index = 0;
    for (const auto cell : scratch.goal_cells) {
        const auto distance = cell == outside ? unvisited : scratch.distances[at(cell)];
        if (distance != unvisited && distance < shortest) {
            best = index;
            shortest = distance;
        }
        ++index;
    }
    return best;
}

struct flood_end {
    std::int32_t cell = outside, goal = -1;
    std::int64_t expanded = 0;
};

/// Expands breadth first from the start. A single goal stops it inside a level, an ordered list only between levels.
flood_end flood(const collision_map_view& map, const path_request& request, const path_record& window,
                const path_workspace& scratch) {
    const bool ordered = request.mode == path_mode::ordered;
    const auto single = ordered ? outside : cell_of(window, without_plane(request.goal));
    const auto start = cell_of(window, window.start);
    scratch.distances[at(start)] = 0;
    scratch.queue.front() = start;
    std::size_t head = 0, tail = 1;
    flood_end end;
    while (head < tail) {
        if (ordered)
            end.goal = winning_goal(scratch);
        if (end.goal >= 0) {
            end.cell = scratch.goal_cells[at(end.goal)];
            return end;
        }
        for (const auto level = tail; head < level;) {
            const auto cell = scratch.queue[head++];
            const auto tile = tile_of(window, cell);
            ++end.expanded;
            for (std::uint8_t direction = 0; direction < direction_count; ++direction) {
                const auto [dx, dz] = direction_offset(direction);
                const auto next = cell_of(window, {wrap_add(tile.x, dx), wrap_add(tile.z, dz)});
                if (next == outside || scratch.distances[at(next)] != unvisited ||
                    !can_step(map, {tile.x, tile.z, window.plane}, direction, request.agent_size))
                    continue;
                scratch.distances[at(next)] = scratch.distances[at(cell)] + 1;
                scratch.parents[at(next)] = direction;
                if (next == single) {
                    end.cell = next;
                    end.goal = 0;
                    return end;
                }
                scratch.queue[tail++] = next;
            }
        }
    }
    return end;
}

/// The reached cell with the least squared distance to the goal, then the shortest walk, then the lowest Z and X.
std::int32_t nearest_reached(const path_record& window, std::span<const std::int32_t> distances,
                             const tile_coord& goal) noexcept {
    std::int32_t best = outside, cell = 0;
    wide65 least;
    for (const auto distance : distances) {
        if (distance != unvisited) {
            const auto [x, z] = tile_of(window, cell);
            const auto square = square_sum(std::int64_t{x} - goal.x, std::int64_t{z} - goal.z);
            if (best == outside || square < least || (square == least && distance < distances[at(best)])) {
                best = cell;
                least = square;
            }
        }
        ++cell;
    }
    return best;
}

/// Resets the scratch, floods the window that `found` describes and records where the walk ends.
void search_window(const collision_map_view& map, const path_request& request, const path_workspace& scratch,
                   path_result& found) {
    std::ranges::fill(scratch.distances, unvisited);
    std::ranges::fill(scratch.parents, std::uint8_t{0});
    for (std::size_t i = 0; i < scratch.goal_cells.size(); ++i)
        scratch.goal_cells[i] = cell_of(found.path, without_plane(request.goals[i]));

    const auto end = flood(map, request, found.path, scratch);
    const bool partial = end.cell == outside && request.mode == path_mode::single;
    const auto cell = partial ? nearest_reached(found.path, scratch.distances, request.goal) : end.cell;
    if (cell != outside) {
        found.path.endpoint = tile_of(found.path, cell);
        found.path.length = static_cast<std::uint32_t>(scratch.distances[at(cell)]);
    }
    found.reached = end.cell != outside;
    found.goal_index = end.goal;
    found.expanded_cells = end.expanded;
    found.searches = 1;
}

/// Whether the active record, the elements in use and the storage behind them describe one window.
bool describes_window(const path_workspace& workspace) noexcept {
    const auto& window = workspace.active;
    const auto radius = window.side / 2;
    if (window.side % 2 != 1 || radius < 1 || radius > max_search_radius || !fits_window(window.start, radius) ||
        window.origin != plane_tile{window.start.x - radius, window.start.z - radius})
        return false;
    if (workspace.used == path_requirements{})
        return window.length == 0 && window.endpoint == window.start;
    const auto cells = static_cast<std::uint32_t>(window.side) * static_cast<std::uint32_t>(window.side);
    return workspace.used == path_requirements{cells, cells, cells, workspace.used.goals} &&
           holds(workspace, workspace.used) && window.length < cells && cell_of(window, window.endpoint) != outside;
}

/// The cell that this one was discovered from, or outside for an unknown direction or a step out of the window.
std::int32_t predecessor(const path_workspace& workspace, std::int32_t cell) {
    const auto direction = workspace.parents[at(cell)];
    if (direction >= direction_count)
        return outside;
    const auto [dx, dz] = direction_offset(direction);
    const auto tile = tile_of(workspace.active, cell);
    return cell_of(workspace.active, {wrap_add(tile.x, -dx), wrap_add(tile.z, -dz)});
}

/// Whether every cell of the active walk lies one step after its predecessor, back to the start.
bool chain_reaches_start(const path_workspace& workspace) {
    auto cell = cell_of(workspace.active, workspace.active.endpoint);
    for (auto left = workspace.active.length; left != 0; --left) {
        if (!std::cmp_equal(workspace.distances[at(cell)], left))
            return false;
        cell = predecessor(workspace, cell);
        if (cell == outside)
            return false;
    }
    return cell == cell_of(workspace.active, workspace.active.start) && workspace.distances[at(cell)] == 0;
}

} // namespace

std::uint64_t search_ids::take() noexcept {
    auto id = next_.load(std::memory_order_relaxed);
    // The step past the last id wraps to zero, which stays there.
    while (id != 0 && !next_.compare_exchange_weak(id, id + 1, std::memory_order_relaxed)) {
    }
    return id;
}

bool check_window(const path_request& request, product_outcome& outcome) noexcept {
    if (request.radius < 1 || request.radius > max_search_radius)
        fail_argument(outcome, KHAOZ_TILES_PARAMETER_MAX_RADIUS);
    else if (!fits_window(without_plane(request.start), request.radius))
        fail_argument(outcome, KHAOZ_TILES_PARAMETER_START);
    else
        return true;
    return false;
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Keeps the window before the goals, as in path_requirements.
std::optional<path_requirements> path_sizes(std::int32_t radius, std::uint64_t goal_count) noexcept {
    if (goal_count > static_cast<std::uint64_t>(std::numeric_limits<std::int32_t>::max()))
        return std::nullopt;
    const auto side = 2 * static_cast<std::uint32_t>(radius) + 1;
    return path_requirements{side * side, side * side, side * side, static_cast<std::uint32_t>(goal_count)};
}

khaoz_status find_path(const fp::FpScope&, const collision_map_view& map, const path_request& request,
                       path_workspace& workspace, path_requirements& required, path_result& result,
                       product_outcome& outcome) {
    required = {};
    result = {};
    if (!check_window(request, outcome))
        return KHAOZ_OK;

    const bool ordered = request.mode == path_mode::ordered;
    const auto start = without_plane(request.start);
    const auto on_start = [&](const tile_coord& goal) { return without_plane(goal) == start; };
    const bool arrived = ordered ? std::ranges::any_of(request.goals, on_start) : on_start(request.goal);
    const bool opens_window = ordered ? !request.goals.empty() : !arrived;
    path_requirements sizes;
    if (opens_window) {
        // The window always holds a neighbour of the start, so the first expansion reaches the managed size check.
        if (!arrived && !check_size(request.agent_size, outcome))
            return KHAOZ_OK;
        const auto needed = path_sizes(request.radius, ordered ? request.goals.size() : 0);
        if (!needed)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        sizes = *needed;
        if (!holds(workspace, sizes)) {
            required = sizes;
            return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
        }
    }

    path_result found;
    found.path.search = next_search();
    if (found.path.search == 0)
        return KHAOZ_ERROR_UNSUPPORTED;
    found.path.plane = request.plane;
    found.path.start = found.path.endpoint = start;
    found.path.origin = {start.x - request.radius, start.z - request.radius};
    found.path.side = 2 * request.radius + 1;
    found.reached = arrived;
    found.goal_index = arrived ? 0 : -1;
    if (opens_window) {
        // An exception below leaves no active search, since the scratch no longer holds the last one.
        workspace.active = {};
        search_window(map, request,
                      {workspace.distances.first(sizes.distances), workspace.parents.first(sizes.parents),
                       workspace.queue.first(sizes.queue), workspace.goal_cells.first(sizes.goals)},
                      found);
    }
    workspace.active = found.path;
    workspace.used = required = sizes;
    result = found;
    return KHAOZ_OK;
}

khaoz_status read_path(const path_workspace& workspace, const path_result& result, std::span<tile_coord> steps) {
    const auto& path = result.path;
    if (path.search == 0 || path.search != workspace.active.search)
        return KHAOZ_ERROR_STALE_HANDLE;
    if (path != workspace.active || !describes_window(workspace))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (steps.size() < path.length)
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
    if (workspace.used == path_requirements{})
        return KHAOZ_OK;
    if (!chain_reaches_start(workspace))
        return KHAOZ_ERROR_INVALID_ARGUMENT;

    auto cell = cell_of(path, path.endpoint);
    for (auto left = path.length; left != 0; --left) {
        const auto [x, z] = tile_of(path, cell);
        steps[left - 1] = {x, z, path.plane};
        cell = predecessor(workspace, cell);
    }
    return KHAOZ_OK;
}

} // namespace khaoz::worlddata::tiles
