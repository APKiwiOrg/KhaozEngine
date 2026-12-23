#pragma once

#include <array>

namespace khaoz::render {

// One instance of the rigid programs.
struct rigid_image {
    std::array<float, 16> model{};
    std::array<float, 4> tint{};
    std::array<float, 4> emissive{};
    std::array<float, 4> spec_params{};
    float dynamic{};
    float dissolve{};
    float dissolve_edge_width{};
    float dissolve_complement{};
};

static_assert(sizeof(rigid_image) == 128);

} // namespace khaoz::render
