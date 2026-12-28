#pragma once

#include "p1_recording_passes.hpp"

namespace khaoz::render {

struct skinned_mesh_view;

void count_skin_draw(khaoz_render_record_results& result, const skinned_mesh_view& mesh) noexcept;

// Draws the kept skins of one skinning arm over the opaque targets, after the blob decals so a caster hides its blob.
class skin_pass : public recording_pass {
  public:
    explicit skin_pass(bool deforms_on_cpu)
        : recording_pass(recording_slot::opaque, timing_group::model), deforms_on_cpu_(deforms_on_cpu) {}

    pass_access access(const pass_context& context) const final;
    void prepare(pass_context& context) final;
    void record(record_context& context) final;
    void abandon() noexcept final {}

  protected:
    // A pipeline of the frame. Both of an arm share their layouts.
    [[nodiscard]] const frame_pipeline& any_pipeline() const noexcept {
        return *(pipelines_[0] != nullptr ? pipelines_[0] : pipelines_[1]);
    }

  private:
    virtual const frame_pipeline& create_pipeline(pass_context& context, bool dissolving) const = 0;
    virtual void draw(const gfx::recorder& commands, uint32_t index, const packed_skin& skin,
                      const skinned_mesh_view& mesh) const = 0;

    bool deforms_on_cpu_;
    std::array<const frame_pipeline*, 2> pipelines_{};
    gfx::framebuffer_handle framebuffer_;
};

} // namespace khaoz::render
