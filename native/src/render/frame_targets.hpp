#pragma once

#include "gfx/device.hpp"

namespace khaoz::render {

struct frame_target_bindings {
    gfx::layout_handle tone;
    gfx::layout_handle edge;
    gfx::layout_handle blit;
    gfx::resource_binding tone_uniform;
    gfx::resource_binding edge_uniform;
    gfx::resource_binding blit_uniform;
    gfx::sampler_handle linear;
    gfx::sampler_handle point;
};

class frame_targets {
  public:
    frame_targets(gfx::device gpu, uint32_t width, uint32_t height, const frame_target_bindings& bindings);

    [[nodiscard]] bool matches(uint32_t width, uint32_t height) const noexcept;
    void abandon() noexcept;

    [[nodiscard]] gfx::framebuffer_handle opaque() const noexcept { return opaque_.borrow(); }
    [[nodiscard]] gfx::framebuffer_handle color_depth() const noexcept { return color_depth_.borrow(); }
    [[nodiscard]] gfx::framebuffer_handle ping_a() const noexcept { return ping_a_.borrow(); }
    [[nodiscard]] gfx::framebuffer_handle ping_b() const noexcept { return ping_b_.borrow(); }
    [[nodiscard]] gfx::set_handle tone() const noexcept { return tone_.borrow(); }
    [[nodiscard]] gfx::set_handle edge() const noexcept { return edge_.borrow(); }
    [[nodiscard]] gfx::set_handle blit(bool outlined, bool point) const noexcept {
        return blit_[static_cast<size_t>(outlined)][static_cast<size_t>(point)].borrow();
    }

  private:
    using image = gfx::owned_handle<gfx::object_kind::texture>;
    using target = gfx::owned_handle<gfx::object_kind::framebuffer>;
    using set = gfx::owned_handle<gfx::object_kind::resource_set>;

    uint32_t width_;
    uint32_t height_;
    image color_;
    image normal_;
    image depth_color_;
    image depth_;
    std::array<image, 2> ping_;
    target opaque_;
    target color_depth_;
    target ping_a_;
    target ping_b_;
    set tone_;
    set edge_;
    std::array<std::array<set, 2>, 2> blit_;
};

} // namespace khaoz::render
