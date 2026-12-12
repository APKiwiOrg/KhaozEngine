#pragma once

#include "point_shadow_atlases.hpp"
#include "recording_pass.hpp"

namespace khaoz::render {

struct p1_frame_upload;

class point_shadow_pass final : public recording_pass {
  public:
    explicit point_shadow_pass(const p1_frame_upload& buffers)
        : recording_pass(recording_slot::before_opaque), buffers_(buffers) {}

    pass_access access(const pass_context&) const override { return {}; }
    void prepare(pass_context& context) override;
    void record(pass_context& context) override;
    void publish() noexcept override;
    void abandon() noexcept override;

    khaoz_render_point_shadow_layout configure(renderer_state& renderer,
                                               const khaoz_render_point_shadow_settings& settings);
    [[nodiscard]] const point_shadow_atlas* atlas(bool transient) const noexcept { return atlases_.get(transient); }
    [[nodiscard]] std::span<const float> receiver_tail() const noexcept {
        return lights_.empty() ? std::span<const float>{} : std::span<const float>{receivers_};
    }
    [[nodiscard]] std::span<const point_light_image> light_records() const noexcept { return lights_; }

  private:
    struct draw_row {
        std::size_t first_span;
        std::size_t end_span;
    };

    void ensure_pipelines(pass_context& context);
    void prepare_draws(pass_context& context);
    void prepare_receivers(const prepared_frame& frame);
    void record_atlas_rows(pass_context& context);

    const p1_frame_upload& buffers_;
    point_shadow_atlases atlases_;
    point_shadow_history history_;
    point_shadow_casters casters_;
    point_shadow_schedule schedule_;
    std::vector<draw_row> draw_rows_;
    std::vector<point_caster_span> spans_;
    std::vector<point_face_image> face_image_;
    std::vector<point_face_image> previous_faces_;
    std::vector<point_light_image> lights_;
    std::array<float, 76> receivers_{};
    gfx::owned_handle<gfx::object_kind::buffer> uniform_;
    gfx::owned_handle<gfx::object_kind::resource_set> face_set_;
    gfx::owned_handle<gfx::object_kind::resource_layout> layout_;
    const frame_pipeline* caster_pipeline_{};
    const frame_pipeline* clear_pipeline_{};
    uint32_t uniform_bytes_{};
    bool base_cleared_{};
    bool transient_cleared_{};
};

} // namespace khaoz::render
