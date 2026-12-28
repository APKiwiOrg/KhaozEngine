#pragma once

#include "compute_pipeline.hpp"
#include "recording_pass.hpp"

#include <memory>
#include <optional>

namespace khaoz::render {

// What the size of the ocean's buffers and images follows from.
struct water_ocean_shape {
    uint32_t resolution;
    uint32_t cascades;
    bool mipped;

    bool operator==(const water_ocean_shape&) const = default;
};

// What the kernels keep on the GPU for one shape.
class water_ocean_state {
  public:
    water_ocean_state(renderer_state& renderer, const water_ocean_shape& shape);
    void abandon() noexcept;

    [[nodiscard]] const water_ocean_shape& shape() const noexcept { return shape_; }
    [[nodiscard]] recorded_buffer foam() const noexcept;
    // The image the water samples.
    [[nodiscard]] recorded_lut map() const noexcept;
    [[nodiscard]] gfx::owned_handle<gfx::object_kind::resource_set> bind_spectrum(gfx::device gpu,
                                                                                  gfx::buffer_handle spectrum) const;

    void clear_foam(const gfx::recorder& commands) const;
    void evolve(const gfx::recorder& commands, gfx::set_handle spectrum_rows, std::span<const std::byte> block) const;

  private:
    [[nodiscard]] gfx::resource_binding parameter_row() const noexcept;
    [[nodiscard]] gfx::resource_binding work_row() const noexcept;

    water_ocean_shape shape_;
    compute_pipeline rows_;
    compute_pipeline columns_;
    gfx::owned_handle<gfx::object_kind::buffer> parameters_;
    gfx::owned_handle<gfx::object_kind::buffer> work_;
    gfx::owned_handle<gfx::object_kind::buffer> foam_;
    gfx::owned_handle<gfx::object_kind::texture> layers_;
    // A storage binding covers one level, so a chain of levels has an image of its own.
    gfx::owned_handle<gfx::object_kind::texture> levels_;
    gfx::owned_handle<gfx::object_kind::resource_set> column_set_;
};

// Evolves the FFT ocean in the list that draws it. The foam and the time it grew to move with a published record only.
class water_ocean_pass final : public recording_pass {
  public:
    water_ocean_pass() : recording_pass(recording_slot::after_opaque, timing_group::transparents) {}

    [[nodiscard]] pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(record_context& context) override;
    void publish() noexcept override;
    void discard() noexcept override;
    void abandon() noexcept override;

    // The image the water of this record samples. Only a frame with an ocean has one.
    [[nodiscard]] gfx::texture_handle map() const noexcept { return state().map().texture; }
    // What the last recorded ocean left behind, or nothing before the first.
    [[nodiscard]] recorded_lut recorded_map() const noexcept { return live_ ? live_->map() : recorded_lut{}; }
    [[nodiscard]] recorded_buffer recorded_foam() const noexcept { return live_ ? live_->foam() : recorded_buffer{}; }

  private:
    // Names the spectrum, which changes without the shape.
    struct spectrum_binding {
        uint64_t spectrum;
        gfx::owned_handle<gfx::object_kind::resource_set> set;
    };

    [[nodiscard]] const water_ocean_state& state() const noexcept { return pending_ ? *pending_ : *live_; }

    std::unique_ptr<water_ocean_state> live_;
    std::unique_ptr<water_ocean_state> pending_;
    std::unique_ptr<spectrum_binding> live_spectrum_;
    std::unique_ptr<spectrum_binding> pending_spectrum_;
    // Seconds on the frames' wave clock. The last one belongs to the last recorded ocean.
    std::optional<float> last_time_;
    float time_{};
};

} // namespace khaoz::render
