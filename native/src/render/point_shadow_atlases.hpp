#pragma once

#include "gfx/device.hpp"
#include "point_shadow_schedule.hpp"

#include <memory>
#include <optional>

namespace khaoz::render {

struct renderer_state;

struct point_shadow_atlas_shape {
    uint32_t resolution{};
    uint32_t rows{};

    bool operator==(const point_shadow_atlas_shape&) const = default;
};

struct point_shadow_atlas {
    point_shadow_atlas(gfx::device gpu, point_shadow_atlas_shape shape);

    [[nodiscard]] uint32_t width() const noexcept { return shape.resolution * point_shadow_faces; }
    [[nodiscard]] uint32_t height() const noexcept { return shape.resolution * shape.rows; }
    void abandon() noexcept;

    point_shadow_atlas_shape shape;
    gfx::owned_handle<gfx::object_kind::texture> color;
    gfx::owned_handle<gfx::object_kind::texture> depth;
    gfx::owned_handle<gfx::object_kind::framebuffer> framebuffer;
    bool cleared{};
};

class point_shadow_atlases {
  public:
    khaoz_render_point_shadow_layout configure(renderer_state& renderer,
                                               const khaoz_render_point_shadow_settings& settings,
                                               point_shadow_history& history);
    [[nodiscard]] point_shadow_atlas* get(bool transient) const noexcept {
        return transient ? transient_.get() : base_.get();
    }
    [[nodiscard]] khaoz_render_point_shadow_layout layout() const noexcept;
    void abandon() noexcept;

  private:
    void replace_base(renderer_state& renderer, point_shadow_atlas_shape wanted, point_shadow_history& history,
                      uint32_t demand);
    void grow_transient(renderer_state& renderer, uint32_t demand);
    void disable(renderer_state& renderer, point_shadow_history& history);

    std::unique_ptr<point_shadow_atlas> base_;
    std::unique_ptr<point_shadow_atlas> transient_;
    std::optional<point_shadow_atlas_shape> rejected_base_;
    std::optional<point_shadow_atlas_shape> rejected_transient_;
    uint32_t flags_{};
};

} // namespace khaoz::render
