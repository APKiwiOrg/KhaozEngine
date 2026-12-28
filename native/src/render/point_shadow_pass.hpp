#pragma once

#include "point_shadow_atlases.hpp"
#include "recording_pass.hpp"

namespace khaoz::render {

class foliage_upload;
class interior_cut_pass;
struct p1_frame_upload;

inline constexpr std::array point_shadow_target{recording_target{std::string_view{"shadow.point"}}};

class point_shadow_pass final : public recording_pass {
  public:
    point_shadow_pass(const p1_frame_upload& buffers, const skin_uploads& skins, const interior_cut_pass& interiors,
                      const foliage_upload& foliage)
        : recording_pass(recording_slot::before_opaque, timing_group::model), buffers_(buffers), interiors_(interiors),
          foliage_(foliage), skins_(skins) {}

    pass_access access(const pass_context&) const override { return {.writes = point_shadow_target}; }
    void prepare(pass_context& context) override;
    void bind_shared_rows(pass_context& context) override;
    void record(record_context& context) override;
    void publish() noexcept override;
    void discard() noexcept override;
    void abandon() noexcept override;

    khaoz_render_point_shadow_layout configure(renderer_state& renderer, frame_pipeline_cache& cache,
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
        point_shadow_foliage::row plants;
        point_shadow_skins::row skins;
    };

    struct face_draws {
        uint32_t rigid;
        uint32_t plants;
        uint32_t skins;
    };

    void prepare_draws(pass_context& context);
    void prepare_receivers(const prepared_frame& frame);
    void record_atlas_rows(pass_context& context);
    // Draws the rigid spans of a row into one face, then its plants and its skins.
    [[nodiscard]] face_draws draw_face(pass_context& context, const draw_row& row,
                                       gfx::graphics_set_binding face) const;

    const p1_frame_upload& buffers_;
    const interior_cut_pass& interiors_;
    const foliage_upload& foliage_;
    point_shadow_atlases atlases_;
    point_shadow_history history_;
    point_shadow_casters casters_;
    point_shadow_schedule schedule_;
    point_shadow_skins skins_;
    std::vector<draw_row> draw_rows_;
    std::vector<point_caster_span> spans_;
    std::vector<point_light_image> lights_;
    std::array<float, 76> receivers_{};
    bool base_cleared_{};
    bool transient_cleared_{};
};

} // namespace khaoz::render
