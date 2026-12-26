#pragma once

#include <array>

namespace khaoz::render {

struct mesh_shadow_bounds {
    std::array<float, 3> center;
    float radius;

    bool operator==(const mesh_shadow_bounds&) const = default;
};

} // namespace khaoz::render
