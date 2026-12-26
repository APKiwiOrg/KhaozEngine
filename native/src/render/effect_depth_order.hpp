#pragma once

#include "frame_math.hpp"

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <vector>

namespace khaoz::render {

struct effect_depth_entry {
    float depth;
    std::size_t index;
};

inline void sort_effect_depth(std::vector<effect_depth_entry>& entries) {
    std::ranges::sort(entries, [](const effect_depth_entry& left, const effect_depth_entry& right) {
        if (std::isnan(left.depth) != std::isnan(right.depth))
            return std::isnan(left.depth);
        if (left.depth < right.depth)
            return true;
        if (right.depth < left.depth)
            return false;
        return left.index < right.index;
    });
}

inline float effect_depth(frame_vec3 center, frame_vec3 eye, frame_vec3 forward) noexcept {
    return -dot(center - eye, forward);
}

} // namespace khaoz::render
