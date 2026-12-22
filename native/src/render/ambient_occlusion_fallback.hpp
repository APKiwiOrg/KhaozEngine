#pragma once

#include "temporal_resolve_images.hpp"

#include <optional>

namespace khaoz::render {

// The temporal outcome of a frame whose ambient occlusion resources the device refuses.
class ambient_occlusion_fallback {
  public:
    void prepare(const frame_packet& packet, prepared_frame& frame, motion_submissions& submissions,
                 const temporal_latch* last);
    void apply(prepared_frame& frame) noexcept;

  private:
    struct history_images {
        motion_images motion;
        temporal_resolve_images resolve;
    };

    temporal_frame temporal_;
    // Present only when history is valid on one side of the refusal and not on the other.
    std::optional<history_images> images_;
};

} // namespace khaoz::render
