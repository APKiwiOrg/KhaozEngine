#include "pathfinder.hpp"

#include "live_flags.hpp"
#include "movement_rules.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <limits>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

constexpr std::int32_t outside = -1, unvisited = -1;
constexpr std::size_t dense_reset_divisor = 10, dense_nearest_numerator = 2, dense_nearest_denominator = 5;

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

class flag_plane_memo {
    struct entry {
        region_coord key;
        const std::uint16_t* rows;
    };

  public:
    explicit flag_plane_memo(const live_flag_plane& plane) noexcept : plane_(plane) {}

    std::uint16_t operator()(std::int32_t x, std::int32_t z) noexcept {
        return live_flag_plane::at(region(flag_region(x, z)), flag_index(x, z));
    }

    const std::uint16_t* neighbourhood(std::int32_t x, std::int32_t z) noexcept {
        const auto inside = [](std::int32_t tile) { return ((static_cast<std::uint32_t>(tile) - 1U) & 63U) < 62U; };
        return inside(x) && inside(z) ? region(flag_region(x, z)) : nullptr;
    }

  private:
    const std::uint16_t* region(region_coord key) noexcept {
        const auto rx = static_cast<std::uint32_t>(key.rx), rz = static_cast<std::uint32_t>(key.rz);
        const auto slot = ((rz & 3U) << 2U) | (rx & 3U);
        const auto bit = 1U << slot;
        auto& entry_at = slots_[slot];
        if ((known_ & bit) == 0 || entry_at.key != key) {
            entry_at = {key, plane_.region(key)};
            known_ |= bit;
        }
        return entry_at.rows;
    }

    const live_flag_plane& plane_;
    std::array<entry, 16> slots_;
    std::uint32_t known_ = 0;
};

constexpr std::uint32_t coord_bits = 14, coord_mask = (1U << coord_bits) - 1U;
static_assert(static_cast<std::uint32_t>(max_search_radius * 2) <= coord_mask);

std::int32_t pack_local(std::int32_t x, std::int32_t z) noexcept {
    return static_cast<std::int32_t>((static_cast<std::uint32_t>(z) << coord_bits) | static_cast<std::uint32_t>(x));
}

plane_tile unpack_local(std::int32_t packed) noexcept {
    const auto bits = static_cast<std::uint32_t>(packed);
    return {static_cast<std::int32_t>(bits & coord_mask), static_cast<std::int32_t>(bits >> coord_bits)};
}

std::int32_t packed_cell(std::int32_t packed, const path_record& window) noexcept {
    const auto [x, z] = unpack_local(packed);
    return z * window.side + x;
}

struct flood_end {
    std::int32_t cell = outside, goal = -1;
    std::int64_t expanded = 0;
    std::size_t visited = 1;
};

/// A single goal stops at discovery, while ordered goals compete at the end of each level.
template <bool Packed>
flood_end flood(auto& flags, const path_request& request, const path_record& window, const path_workspace& scratch) {
    const bool ordered = request.mode == path_mode::ordered;
    const auto single = ordered ? outside : cell_of(window, without_plane(request.goal));
    const auto side = window.side;
    const auto centre = side / 2;
    scratch.distances[at(cell_of(window, window.start))] = 0;
    scratch.queue.front() = Packed ? pack_local(centre, centre) : cell_of(window, window.start);
    std::size_t head = 0;
    flood_end end;
    while (head < end.visited) {
        if (ordered)
            end.goal = winning_goal(scratch);
        if (end.goal >= 0) {
            end.cell = scratch.goal_cells[at(end.goal)];
            break;
        }
        for (const auto level = end.visited; head < level;) {
            const auto packed = scratch.queue[head++];
            const auto [local_x, local_z] = Packed ? unpack_local(packed) : plane_tile{packed % side, packed / side};
            const auto x = window.origin.x + local_x, z = window.origin.z + local_z;
            const auto distance = scratch.distances[at(local_z * side + local_x)] + 1;
            ++end.expanded;
            const auto expand = [&](auto&& can_step) {
                for (std::uint8_t direction = 0; direction < direction_count; ++direction) {
                    const auto& way = crossings[direction];
                    const auto nx = local_x + way.dx, nz = local_z + way.dz;
                    if (static_cast<std::uint32_t>(nx) >= static_cast<std::uint32_t>(side) ||
                        static_cast<std::uint32_t>(nz) >= static_cast<std::uint32_t>(side))
                        continue;
                    const auto next = nz * side + nx;
                    if (scratch.distances[at(next)] != unvisited || !can_step(way))
                        continue;
                    scratch.distances[at(next)] = distance;
                    scratch.parents[at(next)] = direction;
                    if (next == single) {
                        if constexpr (Packed)
                            scratch.queue[end.visited++] = pack_local(nx, nz);
                        end.cell = next;
                        end.goal = 0;
                        return true;
                    }
                    scratch.queue[end.visited++] = Packed ? pack_local(nx, nz) : next;
                }
                return false;
            };
            if constexpr (Packed) {
                const auto* rows = request.agent_size == 1 ? flags.neighbourhood(x, z) : nullptr;
                if (rows) {
                    auto nearby = [rows](auto tx, auto tz) { return read_live_flag(rows[flag_index(tx, tz)]); };
                    if (expand([&](const crossing& way) { return step_one(nearby, x, z, way); }))
                        return end;
                    continue;
                }
            }
            if (expand([&](const crossing& way) {
                    return step_with(flags, {x, z, window.plane}, way, request.agent_size);
                }))
                return end;
        }
    }
    return end;
}

struct nearest_tile {
    std::int32_t cell = outside;
    wide65 square;
    std::int32_t distance = unvisited;

    void consider(std::int32_t candidate, std::int32_t steps, wide65 separation) noexcept {
        if (cell == outside || separation < square ||
            (separation == square && (steps < distance || (steps == distance && candidate < cell)))) {
            cell = candidate;
            square = separation;
            distance = steps;
        }
    }
};

/// Breaks ties on walk length and then on the row-major index (lowest Z, then X).
template <bool Packed>
std::int32_t nearest_reached(const path_record& window, const path_workspace& scratch, std::size_t visited,
                             const tile_coord& goal) noexcept {
    nearest_tile best;
    if constexpr (Packed) {
        if (visited > scratch.distances.size() * dense_nearest_numerator / dense_nearest_denominator) {
            std::int32_t cell = 0;
            for (std::int32_t z = 0; z < window.side; ++z) {
                const auto dz = std::int64_t{window.origin.z} + z - goal.z;
                for (std::int32_t x = 0; x < window.side; ++x, ++cell) {
                    const auto distance = scratch.distances[at(cell)];
                    if (distance != unvisited)
                        best.consider(cell, distance, square_sum(std::int64_t{window.origin.x} + x - goal.x, dz));
                }
            }
            return best.cell;
        }
    }
    for (const auto packed : scratch.queue.first(visited)) {
        const auto cell = Packed ? packed_cell(packed, window) : packed;
        const auto local = unpack_local(packed);
        const auto [x, z] =
            Packed ? plane_tile{window.origin.x + local.x, window.origin.z + local.z} : tile_of(window, cell);
        const auto square = square_sum(std::int64_t{x} - goal.x, std::int64_t{z} - goal.z);
        best.consider(cell, scratch.distances[at(cell)], square);
    }
    return best.cell;
}

template <bool Packed>
std::size_t search_window(auto& flags, const path_request& request, const path_workspace& scratch, path_result& found) {
    const auto end = flood<Packed>(flags, request, found.path, scratch);
    const bool partial = end.cell == outside && request.mode == path_mode::single;
    const auto cell = partial ? nearest_reached<Packed>(found.path, scratch, end.visited, request.goal) : end.cell;
    if (cell != outside) {
        found.path.endpoint = tile_of(found.path, cell);
        found.path.length = static_cast<std::uint32_t>(scratch.distances[at(cell)]);
    }
    found.reached = end.cell != outside;
    found.goal_index = end.goal;
    found.expanded_cells = end.expanded;
    found.searches = 1;
    return end.visited;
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
        const path_workspace scratch{workspace.distances.first(sizes.distances), workspace.parents.first(sizes.parents),
                                     workspace.queue.first(sizes.queue), workspace.goal_cells.first(sizes.goals)};
        std::ranges::fill(scratch.distances, unvisited);
        std::ranges::fill(scratch.parents, std::uint8_t{0});
        for (std::size_t i = 0; i < scratch.goal_cells.size(); ++i)
            scratch.goal_cells[i] = cell_of(found.path, without_plane(request.goals[i]));
        auto flags = [&](auto x, auto z) { return flags_at(map, {x, z, request.plane}); };
        search_window<false>(flags, request, scratch, found);
    }
    workspace.active = found.path;
    workspace.used = required = sizes;
    result = found;
    return KHAOZ_OK;
}

live_path_plan plan_live_path(const khaoz_tiles_path_question& question,
                              std::span<const khaoz_tiles_tile_coord> batch_goals) noexcept {
    live_path_plan plan;
    const bool ordered = question.mode == KHAOZ_TILES_PATH_ORDERED;
    const auto& start = question.start;
    auto& request = plan.request;
    request = {question.plane,
               {start.x, start.z, start.plane},
               ordered ? path_mode::ordered : path_mode::single,
               {},
               {},
               question.agent_size,
               question.radius};
    if (!check_window(request, plan.outcome))
        return plan;
    if (question.mode > KHAOZ_TILES_PATH_ORDERED || (!ordered && question.goal_count != 1) ||
        question.first_goal > batch_goals.size() || question.goal_count > batch_goals.size() - question.first_goal ||
        question.goal_count > static_cast<std::uint32_t>(std::numeric_limits<std::int32_t>::max()) ||
        std::ranges::any_of(question.reserved, [](auto byte) { return byte != 0; })) {
        fail_argument(plan.outcome, KHAOZ_TILES_PARAMETER_NONE);
        return plan;
    }
    plan.goals = batch_goals.subspan(question.first_goal, question.goal_count);
    if (!ordered) {
        const auto& goal = plan.goals.front();
        request.goal = {goal.x, goal.z, goal.plane};
    }
    const bool arrived =
        std::ranges::any_of(plan.goals, [&](const auto& goal) { return goal.x == start.x && goal.z == start.z; });
    const bool opens_window = ordered ? !plan.goals.empty() : !arrived;
    plan.immediate = !opens_window && arrived;
    if (opens_window && (arrived || check_size(request.agent_size, plan.outcome)))
        plan.sizes = path_sizes(request.radius, ordered ? question.goal_count : 0).value_or(path_requirements{});
    return plan;
}

path_result find_live_path(const live_map::reading& map, const live_path_plan& plan, khaoz_tiles_path_scratch& scratch,
                           std::span<khaoz_tiles_tile_coord> steps) {
    path_result found;
    found.reached = plan.immediate;
    found.goal_index = plan.immediate ? 0 : -1;
    if (plan.sizes.distances == 0)
        return found;

    const auto& request = plan.request;
    const auto start = without_plane(request.start);
    auto& path = found.path;
    path.plane = request.plane;
    path.start = path.endpoint = start;
    path.origin = {start.x - request.radius, start.z - request.radius};
    path.side = 2 * request.radius + 1;

    const path_workspace work{{scratch.distances, plan.sizes.distances},
                              {scratch.parents, plan.sizes.parents},
                              {scratch.queue, plan.sizes.queue},
                              {scratch.goal_cells, plan.sizes.goals}};
    if (scratch.clean_cells < plan.sizes.distances) {
        std::ranges::fill(work.distances.subspan(scratch.clean_cells), unvisited);
        scratch.clean_cells = plan.sizes.distances;
    }
    for (std::size_t i = 0; i < work.goal_cells.size(); ++i)
        work.goal_cells[i] = cell_of(path, {plan.goals[i].x, plan.goals[i].z});

    const live_flag_plane plane(map, request.plane);
    flag_plane_memo flags(plane);
    const auto visited = search_window<true>(flags, request, work, found);
    if (path.length != 0 && path.length <= steps.size()) {
        auto cell = cell_of(path, path.endpoint);
        for (auto left = path.length; left != 0; --left) {
            const auto [x, z] = tile_of(path, cell);
            steps[left - 1] = {x, z, path.plane};
            const auto& way = crossings[work.parents[at(cell)]];
            cell -= way.dz * path.side + way.dx;
        }
    }
    if (visited > work.distances.size() / dense_reset_divisor)
        std::ranges::fill(work.distances, unvisited);
    else
        for (const auto packed : work.queue.first(visited))
            work.distances[at(packed_cell(packed, path))] = unvisited;
    return found;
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
