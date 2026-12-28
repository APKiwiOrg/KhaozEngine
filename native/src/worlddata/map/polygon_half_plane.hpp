#pragma once

#include <span>

namespace khaoz::worlddata::map {

template <typename Point, typename Distance, typename Side, typename Intersection, typename Keep>
bool clip_polygon_side(std::span<const Point> input, int winding, Side side, Intersection intersection, Keep keep) {
    if (input.empty())
        return true;
    auto previous = input.back();
    Distance previous_distance{};
    if (!side(previous, previous_distance))
        return false;
    for (const auto& current : input) {
        Distance distance{};
        if (!side(current, distance))
            return false;
        const bool inside = winding * distance.sign() >= 0;
        if (inside != (winding * previous_distance.sign() >= 0) &&
            !intersection(previous, current, previous_distance, distance))
            return false;
        if (inside && !keep(current))
            return false;
        previous = current;
        previous_distance = distance;
    }
    return true;
}

} // namespace khaoz::worlddata::map
