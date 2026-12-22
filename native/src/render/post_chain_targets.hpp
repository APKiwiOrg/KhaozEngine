#pragma once

#include "pass_resources.hpp"
#include "temporal_state.hpp"

namespace khaoz::render {

// The display-size chain images of a resolving view, apart from the scene targets a later view can replace.
class display_post_targets {
  public:
    void prepare(gfx::device gpu, const temporal_frame& frame);
    [[nodiscard]] pass_resources& resources() noexcept { return resources_; }
    void abandon() noexcept { resources_.abandon(); }

  private:
    pass_resources resources_;
};

} // namespace khaoz::render
