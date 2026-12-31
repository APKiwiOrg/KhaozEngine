#pragma once

#include "render/gfx/device.hpp"

#include <vector>

namespace khaoz::render::canvas {

struct layer_size {
    uint32_t width;
    uint32_t height;

    bool operator==(const layer_size&) const = default;
};

struct layer_target {
    gfx::texture_handle picture;
    gfx::framebuffer_handle framebuffer;
};

class layer_targets {
  public:
    explicit layer_targets(gfx::device device) noexcept : device_(device) {}

    void begin() noexcept;
    [[nodiscard]] layer_target acquire(layer_size size);
    void abandon() noexcept;

  private:
    struct image {
        layer_size size;
        gfx::owned_handle<gfx::object_kind::texture> picture;
        gfx::owned_handle<gfx::object_kind::framebuffer> framebuffer;
        bool used{};

        [[nodiscard]] layer_target target() const noexcept { return {picture.borrow(), framebuffer.borrow()}; }
    };

    gfx::device device_;
    std::vector<image> images_;
};

} // namespace khaoz::render::canvas
