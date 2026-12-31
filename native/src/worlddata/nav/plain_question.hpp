#pragma once

#include "endpoint_snap.hpp"
#include "route_pull.hpp"
#include "sight_line.hpp"

namespace khaoz::worlddata::nav {

/// What a point question of a plain map does before and after its search: its ends snap ring by ring, a goal in sight
/// needs no search, and its route is pulled tight.
struct plain_question {
    std::optional<endpoint_snap> rings;
    std::optional<sight_line> line;
    route_pull pull;
    ground_point start{}, goal{};

    void release() noexcept {
        rings.reset();
        line.reset();
    }
};

} // namespace khaoz::worlddata::nav
