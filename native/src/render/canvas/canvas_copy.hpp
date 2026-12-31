#pragma once

#include "canvas_quads.hpp"

namespace khaoz::render::canvas {

struct copy_candidate {
    const instance& item;
    gpu::texture_sampling_extent texture;
    uint32_t sampler;
};

[[nodiscard]] bool copy_picture(const copy_candidate& source, quad middle, std::vector<quad>& pieces);
[[nodiscard]] bool copy_frame(const copy_candidate& source, quad middle, std::vector<quad>& pieces);

} // namespace khaoz::render::canvas
