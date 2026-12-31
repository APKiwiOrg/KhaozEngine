#pragma once

#include "collision_map.hpp"
#include "live_map.hpp"
#include "product_read.hpp"

#include <atomic>
#include <cstdint>
#include <optional>
#include <span>

namespace khaoz::worlddata::tiles {

/// The largest half width of a search window, the managed MaxSearchRadius.
inline constexpr std::int32_t max_search_radius = 4096;

/// A tile on the plane that the search names.
struct plane_tile {
    std::int32_t x = 0, z = 0;
    bool operator==(const plane_tile&) const = default;
};

enum class path_mode : std::uint8_t { single, ordered };

/// The planes on the start and the goals are ignored.
struct path_request {
    std::int32_t plane = 0;
    tile_coord start{};
    path_mode mode = path_mode::single;
    /// The goal of a single search.
    tile_coord goal{};
    /// The goals of an ordered search. The shortest walk wins, then the lowest index.
    std::span<const tile_coord> goals{};
    std::int32_t agent_size = 1, radius = 64;
};

/// Element counts of the four scratch arrays.
struct path_requirements {
    std::uint32_t distances = 0, parents = 0, queue = 0, goals = 0;
    bool operator==(const path_requirements&) const = default;
};

/// The window of one search and the end of its walk. No search has the id zero.
struct path_record {
    std::uint64_t search = 0;
    std::int32_t plane = 0;
    /// The origin is the tile of the window with the lowest x and z.
    plane_tile start{}, origin{}, endpoint{};
    std::int32_t side = 0;
    std::uint32_t length = 0;
    bool operator==(const path_record&) const = default;
};

/// Scratch that one search at a time borrows. The four arrays share no storage with each other or with the goals.
struct path_workspace {
    std::span<std::int32_t> distances;
    std::span<std::uint8_t> parents;
    std::span<std::int32_t> queue, goal_cells;
    /// The last search that finished here and the elements it left for read_path.
    path_record active{};
    path_requirements used{};
};

struct path_result {
    path_record path{};
    /// False for a partial walk, which ends on the nearest tile that a single search reached.
    bool reached = false;
    /// The winner of an ordered search, or 0 for a single goal that was reached.
    std::int32_t goal_index = -1;
    /// Cells taken off the queue, and 1 for a search that opened the window.
    std::int64_t expanded_cells = 0;
    std::uint32_t searches = 0;
};

/// Issues each search id once.
class search_ids {
  public:
    explicit search_ids(std::uint64_t first = 1) noexcept : next_(first) {}
    /// The next id, or zero for good once the last one is out.
    [[nodiscard]] std::uint64_t take() noexcept;

  private:
    std::atomic<std::uint64_t> next_;
};

/// The first check of every search: the radius, then the edges of the window. It reads no goal.
[[nodiscard]] bool check_window(const path_request& request, product_outcome& outcome) noexcept;

/// The scratch of a valid radius, or nothing for more goals than an i32 index can name.
[[nodiscard]] std::optional<path_requirements> path_sizes(std::int32_t radius, std::uint64_t goal_count) noexcept;

/// The managed FindPath and FindPathToAny. A failed argument is an outcome, and short scratch only gets its counts.
[[nodiscard]] khaoz_status find_path(const fp::FpScope& scope, const collision_map_view& map,
                                     const path_request& request, path_workspace& workspace,
                                     path_requirements& required, path_result& result, product_outcome& outcome);

struct live_path_plan {
    path_request request;
    std::span<const khaoz_tiles_tile_coord> goals;
    path_requirements sizes;
    product_outcome outcome;
    bool immediate = false;
};

[[nodiscard]] live_path_plan plan_live_path(const khaoz_tiles_path_question& question,
                                            std::span<const khaoz_tiles_tile_coord> batch_goals) noexcept;

/// Uses prepared scratch, writes the path when it fits, and restores the unvisited distances.
[[nodiscard]] path_result find_live_path(const live_map::reading& map, const live_path_plan& plan,
                                         khaoz_tiles_path_scratch& scratch, std::span<khaoz_tiles_tile_coord> steps);

/// Checks the whole chain of the active search, then writes its steps in walk order without the start.
[[nodiscard]] khaoz_status read_path(const path_workspace& workspace, const path_result& result,
                                     std::span<tile_coord> steps);

} // namespace khaoz::worlddata::tiles
