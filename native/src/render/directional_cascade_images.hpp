#pragma once

#include "directional_cascade_math.hpp"

#include <cstddef>

namespace khaoz::render {

using cascade_receiver_tail = std::array<float, 76>;
using cascade_depth_image = std::array<float, 256>;
inline constexpr std::size_t cascade_receiver_offset = 688 / sizeof(float);
inline constexpr uint32_t cascade_depth_slot_bytes = 256;
inline constexpr std::size_t cascade_interior_offset = 96 / sizeof(float);

cascade_receiver_tail pack_cascade_receivers(const cascade_fits& fits,
                                             const khaoz_render_shadow_settings& settings) noexcept;
void pack_cascade_depth(cascade_depth_image& image, const cascade_fits& fits, uint32_t resolution,
                        const float (&origin)[3], bool fused_transforms) noexcept;

} // namespace khaoz::render
