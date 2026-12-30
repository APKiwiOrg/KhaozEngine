#pragma once

#include "map.hpp"

namespace khaoz::worlddata::nav {

enum class goal_kind : uint8_t { point, capsule, box, reach_point, cells };

struct search_goal {
    goal_kind kind{};
    khaoz_nav_vector anchor{}, target{}, half_extents{};
    float extent{}, range{}, target_radius{}, target_half_height{}, body_radius{}, body_half_height{};
    double yaw_cosine{1.0}, yaw_sine{};
    std::span<const node> cells;
};

[[nodiscard]] bool valid_goal(const search_goal& goal) noexcept;
[[nodiscard]] bool reaches(const search_goal& goal, khaoz_nav_vector feet) noexcept;

} // namespace khaoz::worlddata::nav
