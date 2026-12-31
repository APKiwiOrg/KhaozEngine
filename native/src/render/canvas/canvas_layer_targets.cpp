#include "canvas_layer_targets.hpp"

#include <algorithm>
#include <array>
#include <utility>

namespace khaoz::render::canvas {

void layer_targets::begin() noexcept {
    for (auto& entry : images_)
        entry.used = false;
}

layer_target layer_targets::acquire(layer_size size) {
    if (auto found =
            std::ranges::find_if(images_, [&](const image& entry) { return !entry.used && entry.size == size; });
        found != images_.end()) {
        found->used = true;
        return found->target();
    }

    const gfx::texture_desc desc{.width = size.width,
                                 .height = size.height,
                                 .format = gfx::pixel_format::rgba16_float,
                                 .usage = gfx::texture_usage::render_target | gfx::texture_usage::sampled};
    auto picture = device_.create_texture(desc);
    auto framebuffer = device_.create_framebuffer(std::array{picture.borrow()});
    return images_.emplace_back(size, std::move(picture), std::move(framebuffer), true).target();
}

void layer_targets::abandon() noexcept {
    for (auto& entry : images_) {
        entry.framebuffer.abandon();
        entry.picture.abandon();
    }
}

} // namespace khaoz::render::canvas
