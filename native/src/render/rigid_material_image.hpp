#pragma once

#include <array>
#include <cstdint>

namespace khaoz::render {

struct rigid_material_image {
    std::array<float, 4> emissive{};
    float alpha_cutoff{};
    uint32_t overrides{};
};

static_assert(sizeof(rigid_material_image) == 24);

} // namespace khaoz::render
