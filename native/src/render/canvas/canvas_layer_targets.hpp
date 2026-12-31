#pragma once

#include "gpu/recording_lifetime.hpp"
#include "render/gfx/device.hpp"

#include <memory>
#include <vector>

namespace khaoz::render::canvas {

class images;

struct layer_size {
    uint32_t width;
    uint32_t height;

    bool operator==(const layer_size&) const = default;
};

struct layer_target {
    gfx::texture_handle picture;
    gfx::framebuffer_handle framebuffer;
    layer_size extent;
};

[[nodiscard]] layer_size layer_capacity(layer_size content, uint32_t pixel_limit) noexcept;
[[nodiscard]] gfx::pixel_format layer_format(gfx::pixel_format target) noexcept;

class layer_targets {
  public:
    explicit layer_targets(gfx::device device) noexcept : device_(device) {}

    void begin(images& bindings, const gpu::recording_lifetime_info& lifetime = {});
    [[nodiscard]] layer_target acquire(layer_size size, gfx::pixel_format format);
    [[nodiscard]] uint64_t bytes() const noexcept { return bytes_; }
    // Counts the recordings, however many calls each one had.
    [[nodiscard]] uint64_t recording() const noexcept { return epoch_; }
    void abandon() noexcept;

  private:
    struct image {
        layer_size size;
        gfx::pixel_format format;
        gfx::owned_handle<gfx::object_kind::texture> picture;
        gfx::owned_handle<gfx::object_kind::framebuffer> framebuffer;
        uint64_t last_use;
        uint64_t last_call;
        std::weak_ptr<const void> recording;

        [[nodiscard]] layer_target target() const noexcept { return {picture.borrow(), framebuffer.borrow(), size}; }
        [[nodiscard]] uint64_t bytes() const noexcept;
    };

    gfx::device device_;
    std::vector<image> images_;
    std::vector<std::weak_ptr<const void>> recordings_;
    std::weak_ptr<const void> split_recording_;
    uint64_t epoch_{};
    uint64_t call_{};
    uint64_t bytes_{};
};

} // namespace khaoz::render::canvas
