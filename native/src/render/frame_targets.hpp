#pragma once

#include "frame_output_signature.hpp"
#include "gfx/device.hpp"

#include <memory>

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
    frame_targets(gfx::device gpu, frame_target_key key, uint64_t generation, const frame_target_bindings& bindings);

    void abandon() noexcept;

    [[nodiscard]] const frame_target_layout& layout() const noexcept { return layout_; }
    [[nodiscard]] uint64_t generation() const noexcept { return generation_; }
    [[nodiscard]] gfx::texture_handle attachment(frame_target kind) const { return images_.at(index(kind)).borrow(); }
    [[nodiscard]] gfx::texture_handle texture(frame_target kind) const;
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

    static constexpr size_t index(frame_target kind) noexcept { return static_cast<size_t>(kind); }

    frame_target_layout layout_;
    uint64_t generation_;
    std::array<image, frame_target_count> images_;
    std::array<image, frame_target_count> resolved_;
    target opaque_;
    target color_depth_;
    target ping_a_;
    target ping_b_;
    set tone_;
    set edge_;
    std::array<std::array<set, 2>, 2> blit_;
};

class frame_target_cache {
  public:
    [[nodiscard]] const frame_targets& ensure(gfx::device gpu, frame_target_key key,
                                              const frame_target_bindings& bindings);
    void abandon() noexcept;

  private:
    std::unique_ptr<frame_targets> active_;
};

} // namespace khaoz::render
