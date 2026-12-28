#pragma once

#include "temporal_resolve_passes.hpp"

namespace khaoz::render {

// Shows what the resolve of this view decided, so a later view of the frame draws nothing.
class temporal_debug_view final : public recording_pass {
  public:
    explicit temporal_debug_view(const temporal_resolve_pass& resolve)
        : recording_pass(recording_slot::after_blit, timing_group::post), resolve_(resolve) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(record_context& context) override;
    void abandon() noexcept override {}

  private:
    const temporal_resolve_pass& resolve_;
    temporal_draw draw_;
};

} // namespace khaoz::render
