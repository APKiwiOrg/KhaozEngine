#pragma once

#include "temporal_state.hpp"

#include <optional>

namespace khaoz::render {

// The temporal outcome of a frame whose ambient occlusion resources the device refuses.
class ambient_occlusion_fallback {
  public:
    void prepare(const frame_packet& packet, prepared_frame& frame, motion_submissions& submissions,
                 const temporal_latch* last);
    void apply(prepared_frame& frame) noexcept;

  private:
    temporal_frame temporal_;
    // Present only when history is valid on one side of the refusal and not on the other.
    std::optional<motion_images> motion_;
};

} // namespace khaoz::render
