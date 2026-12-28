#pragma once

#include "temporal_resolve_passes.hpp"

#include <optional>

namespace khaoz::render {

// The staged counts of the last record that sampled them.
struct temporal_count_grid {
    gfx::texture_handle staged;
    int64_t frame_index;

    // Waits for the submitted list that recorded the grid.
    [[nodiscard]] khaoz_render_temporal_counts read(gfx::device gpu) const;
};

// Samples the resolve on request into a small grid, copied to a staging image that waits for the caller to read it.
class temporal_count_probe final : public recording_pass {
  public:
    explicit temporal_count_probe(const temporal_resolve_pass& resolve)
        : recording_pass(recording_slot::after_opaque, timing_group::post), resolve_(resolve) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(record_context& context) override;
    void publish() noexcept override { armed_ = recorded_; }
    void abandon() noexcept override;

    [[nodiscard]] std::optional<temporal_count_grid> armed() const noexcept;

  private:
    const temporal_resolve_pass& resolve_;
    gfx::owned_handle<gfx::object_kind::texture> grid_;
    gfx::owned_handle<gfx::object_kind::framebuffer> target_;
    gfx::owned_handle<gfx::object_kind::texture> staging_;
    temporal_draw draw_;
    int64_t recorded_{};
    std::optional<int64_t> armed_;
};

} // namespace khaoz::render
