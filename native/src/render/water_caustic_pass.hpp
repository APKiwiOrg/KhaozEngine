#pragma once

#include "recording_pass.hpp"
#include "staged_buffer.hpp"

#include <memory>
#include <string_view>

namespace khaoz::render {

class rigid_binding_table;

// Where the surface of each body lands its light and how dense that light is, one column a layer.
struct water_caustic_atlases {
    static constexpr uint32_t field_texels = 512;
    static constexpr uint32_t map_texels = 1024;

    water_caustic_atlases(gfx::device gpu, uint32_t layer_count);
    void abandon() noexcept;

    uint32_t layers;
    bool drawn{};
    gfx::owned_handle<gfx::object_kind::texture> field;
    gfx::owned_handle<gfx::object_kind::texture> map;
    gfx::owned_handle<gfx::object_kind::framebuffer> field_target;
    gfx::owned_handle<gfx::object_kind::framebuffer> map_target;
};

// Larger atlases wait beside the recorded ones until the record publishes, as its buffers do.
class water_caustic_pass final : public recording_pass {
  public:
    water_caustic_pass() : recording_pass(recording_slot::before_opaque, timing_group::model) {}

    [[nodiscard]] pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(record_context& context) override;
    void publish() noexcept override;
    void discard() noexcept override;
    void abandon() noexcept override;

    // The layers of the recorded atlases, which only ever grow.
    [[nodiscard]] uint32_t layers() const noexcept { return live_ ? live_->layers : 0; }
    // The atlas of a diagnostic kind once a record has drawn it, otherwise no texture.
    [[nodiscard]] recorded_lut drawn_atlas(uint32_t kind) const noexcept;

  private:
    struct caustic_program {
        std::string_view id;
        const frame_pipeline* pipeline{};
        gfx::set_handle set{};
    };

    [[nodiscard]] const water_caustic_atlases& atlases() const noexcept { return pending_ ? *pending_ : *live_; }
    void prepare_draws(pass_context& context);
    void draw_field(const pass_context& context) const;
    void draw_map(const pass_context& context) const;

    std::unique_ptr<water_caustic_atlases> live_;
    std::unique_ptr<water_caustic_atlases> pending_;
    // The table whose row names the pending map, and the row to put back when the record is refused.
    rigid_binding_table* rows_{};
    gfx::resource_binding recorded_row_{};
    bool draws_{};
    staged_buffer slots_{{sizeof(water_caustic_slot), water_caustic_plan::maximum_layers, gfx::buffer_usage::uniform}};
    staged_buffer instances_{
        {sizeof(frame_vec3), water_caustic_images::maximum_body_instances, gfx::buffer_usage::vertex}};
    caustic_program field_{"water.caustic-field"};
    caustic_program subtract_{"water.caustic-subtract"};
    caustic_program sheet_{"water.caustic-sheet"};
};

} // namespace khaoz::render
