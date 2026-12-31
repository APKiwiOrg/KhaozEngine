#include "canvas_layer_targets.hpp"
#include "canvas_images.hpp"

#include <algorithm>
#include <array>
#include <utility>

namespace khaoz::render::canvas {

layer_size layer_capacity(layer_size content, uint32_t pixel_limit) noexcept {
    constexpr uint64_t step = 64;
    const auto bucket = [pixel_limit](uint32_t extent) {
        return static_cast<uint32_t>(std::min(uint64_t{pixel_limit}, ((uint64_t{extent} + step - 1) / step) * step));
    };
    return {bucket(content.width), bucket(content.height)};
}

gfx::pixel_format layer_format(gfx::pixel_format target) noexcept {
    using enum gfx::pixel_format;
    switch (target) {
    case r8_unorm:
        return rgba8_unorm;
    case r32_float:
    case rg16_float:
        return rgba16_float;
    default:
        return target;
    }
}

uint64_t layer_targets::image::bytes() const noexcept {
    const uint32_t pixel_bytes = format == gfx::pixel_format::rgba16_float   ? 8
                                 : format == gfx::pixel_format::rgba32_float ? 16
                                                                             : 4;
    return uint64_t{size.width} * size.height * pixel_bytes;
}

void layer_targets::begin(images& bindings) {
    constexpr uint64_t idle_recordings = 8;
    ++epoch_;
    std::erase_if(images_, [&](const image& entry) {
        if (epoch_ - entry.last_use < idle_recordings)
            return false;
        bindings.release_sets_naming(entry.picture.borrow());
        bytes_ -= entry.bytes();
        return true;
    });
}

layer_target layer_targets::acquire(layer_size size, gfx::pixel_format format) {
    if (auto found = std::ranges::find_if(images_,
                                          [&](const image& entry) {
                                              return entry.last_use != epoch_ && entry.size == size &&
                                                     entry.format == format;
                                          });
        found != images_.end()) {
        found->last_use = epoch_;
        return found->target();
    }

    const gfx::texture_desc desc{.width = size.width,
                                 .height = size.height,
                                 .format = format,
                                 .usage = gfx::texture_usage::render_target | gfx::texture_usage::sampled};
    auto picture = device_.create_texture(desc);
    auto framebuffer = device_.create_framebuffer(std::array{picture.borrow()});
    const auto& pooled = images_.emplace_back(size, format, std::move(picture), std::move(framebuffer), epoch_);
    bytes_ += pooled.bytes();
    return pooled.target();
}

void layer_targets::abandon() noexcept {
    for (auto& entry : images_) {
        entry.framebuffer.abandon();
        entry.picture.abandon();
    }
}

} // namespace khaoz::render::canvas
