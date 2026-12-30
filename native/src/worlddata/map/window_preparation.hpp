#pragma once

#include "window_inputs.hpp"

#include <cstddef>
#include <span>

namespace khaoz::worlddata::map {

/// The order of MapRenderResidency.Build, which captures the plants first. MapRenderPlan.Prepare alone does not.
enum class window_step : std::uint8_t { scene, plant_inputs, placement_cells, placements, plant_rows, window_roofs };

/// One product of a window. Each window needs a new one, which outlives the preparation.
class window_product {
  public:
    window_product() = default;
    window_product(const window_product&) = delete;
    window_product& operator=(const window_product&) = delete;
    virtual ~window_product() = default;

  protected:
    /// Only a whole window can be read.
    [[nodiscard]] bool whole() const noexcept { return whole_; }

  private:
    friend class window_preparation;

    [[nodiscard]] virtual bool joins(window_step step) const noexcept = 0;
    /// Does one piece of the step and tells whether it was the last.
    [[nodiscard]] virtual bool advance(window_step step, window_inputs& window) = 0;
    virtual void discard() noexcept = 0;

    bool whole_ = false;
};

enum class window_state : std::uint8_t { working, whole, refused };

struct window_failure {
    window_step step;
    window_status status;
    std::optional<refusal> detail;
    std::optional<refusal> capacity;
};

/// Makes all products of one window, or none. Ending the object early gives everything back.
class window_preparation {
  public:
    window_preparation(const open_map& map, std::shared_ptr<const scene_generation> generation,
                       const scene_scope& scope, const scene_acquisition_limits& limits,
                       std::span<window_product* const> products) noexcept;
    window_preparation(const window_preparation&) = delete;
    window_preparation& operator=(const window_preparation&) = delete;
    ~window_preparation();

    [[nodiscard]] window_state state() const noexcept { return state_; }
    /// Does the next piece, such as one capture or one chunk. An ended window stays as it is.
    window_state advance() noexcept;
    [[nodiscard]] const std::optional<window_failure>& failure() const noexcept { return failure_; }
    [[nodiscard]] scene_admission_counts admitted() const;

  private:
    template <typename Work> void attempt(const Work& work) noexcept;
    [[nodiscard]] bool seek() noexcept;
    void piece();
    void finish() noexcept;
    void refuse(window_status status, std::optional<refusal> detail, std::optional<refusal> capacity) noexcept;
    void discard() noexcept;

    std::unique_ptr<window_inputs> inputs_;
    std::vector<window_product*> products_;
    std::size_t row_ = 0;
    std::size_t product_ = 0;
    window_step step_{};
    window_state state_ = window_state::working;
    std::optional<window_failure> failure_;
};

} // namespace khaoz::worlddata::map
