#pragma once

#include "footprint.hpp"

namespace khaoz::worlddata::nav {

class endpoint_request {
  public:
    endpoint_request(const view& view, khaoz_nav_vector feet) noexcept;
    [[nodiscard]] operation next() const noexcept { return next_; }
    [[nodiscard]] std::optional<node> result() const noexcept { return result_; }
    // Takes one operation, or up to that many columns of the current row. Returns how many it took.
    uint32_t step(uint32_t columns = 1) noexcept;

  private:
    const map* map_;
    khaoz_nav_vector feet_;
    footprint_request footprint_;
    operation next_{operation::endpoint_start};
    double best_{std::numeric_limits<double>::infinity()};
    int32_t layer_{};
    node candidate_{};
    std::optional<node> result_;
};

class segment_request {
  public:
    segment_request(const view& view, khaoz_nav_segment segment, bool walk) noexcept;
    [[nodiscard]] operation next() const noexcept;
    [[nodiscard]] bool accepted() const noexcept { return accepted_; }
    uint64_t advance(uint32_t quota = 0) noexcept;
    // Takes one operation, or up to that many columns of the current row. Returns how many it took.
    uint32_t step(uint32_t columns = 1) noexcept;

  private:
    enum class stage : uint8_t { from, to, sweep, crossing, done };

    struct axis {
        int direction{};
        double next{}, stride{};
        void start(int cell, int target, float from, float to, grid_axis grid) noexcept;
        void crossed(int cell, int target) noexcept;
    };

    [[nodiscard]] uint32_t step_endpoint(uint32_t columns) noexcept;
    [[nodiscard]] uint32_t step_sweep(uint32_t columns) noexcept;
    void finish_sweep() noexcept;
    void step_crossing() noexcept;
    void finish(bool accepted) noexcept;

    const view* view_;
    khaoz_nav_segment segment_;
    bool walk_;
    stage stage_;
    endpoint_request endpoint_;
    footprint_request sweep_;
    node from_{}, to_{};
    direction cell_{};
    axis x_, z_;
    bool accepted_{};
};

} // namespace khaoz::worlddata::nav
