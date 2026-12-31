#pragma once

#include "canvas_plan.hpp"
#include "render/gfx/device.hpp"

#include <array>
#include <map>

namespace khaoz::render::canvas {

class images {
  public:
    explicit images(gfx::device device);

    [[nodiscard]] gfx::layout_handle layout() const noexcept { return layout_.borrow(); }
    void require_live(const khaoz_canvas_picture& picture, uint32_t row) const;
    void release_sets_naming(gfx::texture_handle picture);
    [[nodiscard]] gfx::set_handle prepare(image_key key, uint32_t source_row);
    void abandon() noexcept;

  private:
    gfx::device device_;
    gfx::owned_handle<gfx::object_kind::resource_layout> layout_;
    gfx::owned_handle<gfx::object_kind::texture> white_;
    std::array<gfx::owned_handle<gfx::object_kind::sampler>, 4> samplers_;
    std::map<image_key, gfx::owned_handle<gfx::object_kind::resource_set>> sets_;
};

} // namespace khaoz::render::canvas
