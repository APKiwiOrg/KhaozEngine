#pragma once

#include <cstdint>
#include <span>

namespace khaoz::render::text {

// The deviations of a bell curve in pixels.
struct blur_size {
    float across;
    float down;
};

// How many pixels a blur of this deviation reaches.
[[nodiscard]] int blur_reach(float deviation) noexcept;
// Blurs rows of one byte a pixel in place. What would leave the picture is lost.
void blur(std::span<uint8_t> pixels, int width, const blur_size& size);

} // namespace khaoz::render::text
