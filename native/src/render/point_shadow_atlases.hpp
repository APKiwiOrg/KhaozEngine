#pragma once

#include "point_shadow_faces.hpp"
#include "point_shadow_schedule.hpp"
#include "point_shadow_skins.hpp"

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
    khaoz_render_point_shadow_layout configure(renderer_state& renderer, frame_pipeline_cache& cache,
                                               const khaoz_render_point_shadow_settings& settings,
                                               point_shadow_history& history, point_shadow_skins& skins);
    [[nodiscard]] point_shadow_atlas* get(bool transient) const noexcept {
        return transient ? transient_.get() : base_.get();
    }
    [[nodiscard]] point_shadow_face_ring& faces() const noexcept { return *faces_; }
    [[nodiscard]] const point_shadow_pipelines& pipelines() const noexcept { return pipelines_; }
    void bind_interior(pass_context& context) { pipelines_.bind_interior(context); }
    bool ensure_faces(uint32_t rows);
    [[nodiscard]] const auto& recorded_layout() const noexcept { return recorded_; }
    [[nodiscard]] bool face_status_changed() const noexcept { return face_status_changed_; }
    void publish_face_status() noexcept { face_failure_.log_pending = false; }
    void abandon() noexcept;

  private:
    struct boundary {
        renderer_state& renderer;
        frame_pipeline_cache& cache;
        point_shadow_history& history;
        point_shadow_skins& skins;
    };

    struct layout_request {
        point_shadow_atlas_shape base;
        uint32_t transient_rows{};

        bool operator==(const layout_request&) const = default;
    };

    struct refusal {
        layout_request requested;
        khaoz_render_point_shadow_failure cause;
        uint32_t statics{};
    };

    struct face_growth_refusal {
        uint32_t rows{};
        bool log_pending{};
    };

    void report(refusal failure, bool log) noexcept;
    void apply_layout(const boundary& next, point_shadow_atlas_shape wanted, uint32_t demand);
    khaoz_render_point_shadow_failure replace(const boundary& next, layout_request wanted, bool replace_base);
    void disable(renderer_state& renderer, point_shadow_history& history);
    bool try_release(renderer_state& renderer, point_shadow_history& history);
    [[nodiscard]] khaoz_render_point_shadow_layout face_refusal(bool log) const noexcept;

    point_shadow_pipelines pipelines_;
    std::unique_ptr<point_shadow_atlas> base_;
    std::unique_ptr<point_shadow_atlas> transient_;
    std::unique_ptr<point_shadow_face_ring> faces_;
    std::optional<refusal> rejected_;
    bool default_binding_refused_{};
    khaoz_render_point_shadow_layout reported_{};
    face_growth_refusal face_failure_;
    bool face_status_changed_{};
    khaoz_render_point_shadow_layout recorded_{};
};

} // namespace khaoz::render
