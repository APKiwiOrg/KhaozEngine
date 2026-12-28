#pragma once

#include "p1_recording_passes.hpp"
#include "staged_buffer.hpp"

#include <vector>

namespace khaoz::render {

struct skinned_mesh_view;

inline constexpr uint32_t skin_palette_bytes = KHAOZ_RENDER_MAX_SKIN_BONES * sizeof(khaoz_render_bone_matrix);

// Draws the rest vertices, which the bound program deforms.
void draw_rest(const gfx::recorder& commands, const skinned_mesh_view& mesh);

class skinned_upload final : public recording_pass {
  public:
    skinned_upload() : recording_pass(recording_slot::frame_begin, timing_group::model) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(record_context& context) override;
    void publish() noexcept override;
    void discard() noexcept override;
    void abandon() noexcept override;

    // The first slot of a buffer, which a draw moves with its dynamic offset.
    [[nodiscard]] gfx::resource_binding header() const noexcept {
        return {headers_.buffer().id(), 0, sizeof(skin_header_slot)};
    }
    [[nodiscard]] gfx::set_handle palette_set(pass_context& context, gfx::layout_handle layout) const;

  private:
    static constexpr uint32_t minimum_slots = 8;

    staged_buffer headers_{{sizeof(skin_header_slot), minimum_slots, gfx::buffer_usage::uniform}};
    staged_buffer palettes_{{skin_palette_bytes, minimum_slots, gfx::buffer_usage::uniform}};
    std::vector<std::byte> palette_image_;
};

} // namespace khaoz::render
