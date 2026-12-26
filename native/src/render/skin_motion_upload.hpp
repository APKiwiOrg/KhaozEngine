#pragma once

#include "p1_recording_passes.hpp"
#include "staged_buffer.hpp"

#include <span>
#include <vector>

namespace khaoz::render {

// A world and a full palette, up to the next offset a draw can move to.
inline constexpr uint32_t previous_skin_bytes = 8448;

// Uploads the last pose of each kept skin in the form its arm reads, in frames that write motion.
class skin_motion_upload final : public recording_pass {
  public:
    explicit skin_motion_upload(const p1_frame_upload& frame)
        : recording_pass(recording_slot::frame_begin), frame_(frame) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(pass_context& context) override;
    void publish() noexcept override;
    void discard() noexcept override;
    void abandon() noexcept override;

    // The motion block and the first slot, which a draw moves with its dynamic offset.
    [[nodiscard]] gfx::set_handle posed_set(pass_context& context, gfx::layout_handle layout) const;
    // The motion block alone, beside the positions a deformed draw reads as stream 2.
    [[nodiscard]] gfx::set_handle deformed_set(pass_context& context, gfx::layout_handle layout) const;
    [[nodiscard]] gfx::buffer_handle positions() const noexcept { return positions_.buffer(); }

  private:
    [[nodiscard]] std::span<std::byte> palette_slots(std::size_t skins) {
        return std::span{palette_image_}.first(skins * previous_skin_bytes);
    }
    void pack_palettes(const pass_context& context);
    void pack_positions(const pass_context& context);

    const p1_frame_upload& frame_;
    staged_buffer palettes_{{previous_skin_bytes, 8, gfx::buffer_usage::uniform}};
    staged_buffer positions_{{sizeof(frame_vec3), 4096, gfx::buffer_usage::vertex}};
    // Never shrinks while motion lasts, because the end of a slot keeps what an earlier frame left there.
    std::vector<std::byte> palette_image_;
    std::vector<frame_vec3> position_image_;
};

} // namespace khaoz::render
