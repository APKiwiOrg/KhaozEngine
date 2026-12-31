#pragma once

#include "gpu/texture_sampling_extent.hpp"

#include "canvas_plan.hpp"
#include "render/gfx/device.hpp"

#include <array>
#include <memory>

namespace khaoz::render::canvas {

using picture_set = gfx::owned_handle<gfx::object_kind::resource_set>;

class images {
  public:
    explicit images(gfx::device device);

    [[nodiscard]] gfx::layout_handle layout() const noexcept { return layout_.borrow(); }
    [[nodiscard]] gpu::texture_sampling_extent extent(khaoz_gpu_handle picture) const noexcept;
    void require_live(const khaoz_canvas_picture& picture, uint32_t row) const;
    void release_sets_naming(gfx::texture_handle picture);
    [[nodiscard]] std::shared_ptr<const picture_set> prepare(image_key key, uint32_t source_row);
    void abandon() noexcept;

  private:
    struct cache;
    gfx::device device_;
    gfx::owned_handle<gfx::object_kind::resource_layout> layout_;
    gfx::owned_handle<gfx::object_kind::texture> white_;
    std::array<gfx::owned_handle<gfx::object_kind::sampler>, 4> samplers_;
    std::shared_ptr<cache> sets_;
};

} // namespace khaoz::render::canvas
