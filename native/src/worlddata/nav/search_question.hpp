#pragma once

#include "block_facts.hpp"
#include "search_goal.hpp"

#include <array>

namespace khaoz::worlddata::nav {

enum class incoming_edge : uint8_t { walk, stair, hop, drop };

struct raw_waypoint {
    node cell;
    float x, z;
    incoming_edge incoming;
    /// Whether the way here leaves the level of the cell before it. A hop and a drop always count as such.
    bool new_level{};
};

// The phases up to copy are counted by kind, in the order of the recorded answers. The others have no managed units.
enum class search_phase : uint8_t {
    layer,
    snap,
    member_box,
    member,
    certificate_label,
    certificate_progress,
    unused_wrap,
    seed,
    pop,
    search_progress,
    neighbor,
    link,
    parent,
    reverse,
    decode,
    allocate,
    copy,
    sight,
    pull_run,
    pull_line,
    pull_cell,
    area,
    done
};
inline constexpr std::size_t counted_phases = static_cast<std::size_t>(search_phase::copy) + 1;

enum class search_status : uint8_t { complete, partial, unreachable };
enum class search_state : uint8_t {
    ready,
    work_limit,
    unsupported_frame,
    invalid_goal,
    invalid_start,
    missing_block,
    block_limit
};

struct search_request {
    khaoz_nav_vector start;
    search_goal goal;
    uint32_t cell_limit;
    bool walk_only;
    // Only a plain map reads these two.
    float radius{};
    float snap_radius{};
    uint32_t block_limit{};
    bool close_missing{};
    /// Whether the body does not fit on a point goal that touches a closed block.
    bool goal_closed{};
    /// Whether the route names the start's cell too, because the body only goes back to it.
    bool keeps_start{};
};

struct search_result {
    search_state state{};
    search_status status{search_status::unreachable};
    uint32_t expanded{};
    bool certified{};
    double price{};
    // The block that exists and is not loaded, when the state names one.
    block_place missing{};
    // What the route held before a plain map pulled it tight.
    uint32_t raw_count{};
    bool pulled{};
    bool used_closed{};
    std::span<const raw_waypoint> route;
};

using search_work = std::array<uint64_t, counted_phases>;

} // namespace khaoz::worlddata::nav
