#pragma once

#include "canvas_layer_targets.hpp"

namespace khaoz::render::canvas {

class projection_cache {
  public:
    [[nodiscard]] bool matches(layer_size size, const std::weak_ptr<const void>& recording) const noexcept {
        return size == size_ && gpu::same_recording(recording, recording_);
    }

    void written(layer_size size, const std::weak_ptr<const void>& recording) noexcept {
        size_ = size;
        recording_ = recording;
    }

  private:
    layer_size size_{};
    std::weak_ptr<const void> recording_;
};

} // namespace khaoz::render::canvas
