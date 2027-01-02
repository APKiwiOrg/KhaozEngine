#pragma once

#include "footprint.hpp"
#include "line_crossings.hpp"

namespace khaoz::worlddata::nav {

/// A cell on one level of a column, the height at rest there, which is not a number without one, and the number of
/// levels in the column.
struct level_cell {
    node cell;
    float resting;
    int32_t levels;
};

/// Where the cells of a ground begin along both axes, and the number of the first one.
struct cell_axes {
    grid_axis x, z;
    direction first;
};

/// Whether a body may stand at a point, and the cell that it then rests on.
template <class Ground> class endpoint_request {
  public:
    endpoint_request(const Ground& ground, khaoz_nav_vector feet) noexcept;
    [[nodiscard]] operation next() const noexcept { return next_; }
    [[nodiscard]] std::optional<node> result() const noexcept { return result_; }
    /// Asks about another point.
    void restart(khaoz_nav_vector feet) noexcept {
        feet_ = feet;
        footprint_.restart({feet, feet});
        next_ = operation::endpoint_start;
        best_ = std::numeric_limits<double>::infinity();
        level_ = 0;
        result_.reset();
    }
    [[nodiscard]] const footprint_request<typename Ground::column_source>& footprint() const noexcept {
        return footprint_;
    }
    void take_list() noexcept { footprint_.take_list(); }
    // Takes one operation, or up to that many columns of the current row. Returns how many it took. One that waits for
    // a block changes nothing and is not counted.
    uint32_t step(uint32_t columns = 1) noexcept;

  private:
    [[nodiscard]] uint32_t step_level() noexcept;

    const Ground* ground_;
    khaoz_nav_vector feet_;
    footprint_request<typename Ground::column_source> footprint_;
    operation next_{operation::endpoint_start};
    double best_{std::numeric_limits<double>::infinity()};
    int32_t level_{};
    node candidate_{};
    std::optional<node> result_;
};

/// The check of a straight line, by the columns alone or by each step that it crosses too.
template <class Ground> class segment_request {
  public:
    segment_request(const Ground& ground, khaoz_nav_segment segment, bool walk) noexcept;
    [[nodiscard]] operation next() const noexcept {
        switch (stage_) {
        case stage::from:
        case stage::to:
            return endpoint_.next();
        case stage::sweep:
            return sweep_.next();
        case stage::crossing:
            return operation::cell_crossing;
        case stage::done:
            break;
        }
        return operation::done;
    }
    [[nodiscard]] bool accepted() const noexcept { return accepted_; }
    void take_list() noexcept {
        endpoint_.take_list();
        sweep_.take_list();
    }
    uint64_t advance(uint32_t quota = 0) noexcept;
    // As the step of an endpoint.
    uint32_t step(uint32_t columns = 1) noexcept;

  private:
    enum class stage : uint8_t { from, to, sweep, crossing, done };

    [[nodiscard]] uint32_t step_endpoint(uint32_t columns) noexcept;
    [[nodiscard]] uint32_t step_sweep(uint32_t columns) noexcept;
    void finish_sweep() noexcept;
    void step_crossing() noexcept;
    void finish(bool accepted) noexcept;

    const Ground* ground_;
    khaoz_nav_segment segment_;
    bool walk_;
    stage stage_;
    endpoint_request<Ground> endpoint_;
    footprint_request<typename Ground::column_source> sweep_;
    /// The cell that the line has reached, and the one at its end.
    node cell_{}, to_{};
    axis_crossings x_, z_;
    bool apart_{}, accepted_{};
};

/// Whether the body may stand at a point. False also when the ground then waits for a block.
template <class Ground> [[nodiscard]] bool admits(const Ground& ground, khaoz_nav_vector feet) noexcept {
    endpoint_request standing(ground, feet);
    while (standing.next() != operation::done && !ground.waits())
        standing.step(std::numeric_limits<uint32_t>::max());
    return standing.result().has_value();
}

} // namespace khaoz::worlddata::nav
