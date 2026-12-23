#pragma once

#include "temporal_resolve_passes.hpp"

namespace khaoz::render {

// Shows what the resolve of this view decided, over the finished image. A later view of the frame has no resolve to
// show.
class temporal_debug_view final : public recording_pass {
  public:
    temporal_debug_view(const temporal_uniform_upload& uniforms, const temporal_resolve_pass& resolve)
        : recording_pass(recording_slot::after_blit), uniforms_(uniforms), resolve_(resolve) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(pass_context& context) override;
    void abandon() noexcept override {}

  private:
    const temporal_uniform_upload& uniforms_;
    const temporal_resolve_pass& resolve_;
    temporal_draw draw_;
};

} // namespace khaoz::render
