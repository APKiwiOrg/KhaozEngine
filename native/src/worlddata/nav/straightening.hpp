#pragma once

#include "search_workspace.hpp"
#include "segment.hpp"

namespace khaoz::worlddata::nav {

// The order is that of the recorded work kinds up to the guard, which is charged by its own operations.
enum class straighten_operation : uint8_t {
    validate_feet,
    candidate,
    side_offsets,
    keep_anchor,
    allocate,
    copy,
    segment,
    done
};

[[nodiscard]] constexpr uint32_t work_weight(straighten_operation operation) noexcept {
    switch (operation) {
    case straighten_operation::validate_feet:
    case straighten_operation::side_offsets:
    case straighten_operation::keep_anchor:
        return 5;
    case straighten_operation::candidate:
        return 7;
    case straighten_operation::allocate:
        return 2;
    case straighten_operation::copy:
        return 1;
    case straighten_operation::segment:
    case straighten_operation::done:
        return 0;
    }
    return 0;
}

// Drops waypoints of a raw route where the walk rule admits the centre line and both side lines, one operation at a
// time. It never moves or adds one.
class straightening {
  public:
    // The raw route stays in place until release.
    void begin(const view& selected, khaoz_nav_vector start, int32_t start_layer, std::span<const raw_waypoint> raw);
    [[nodiscard]] straighten_operation next() const noexcept { return next_; }
    [[nodiscard]] operation next_guard() const noexcept { return guard_ ? guard_->next() : operation::done; }
    // Takes one operation, or up to that many columns of the guard's current row. Returns how many it took.
    uint32_t step(uint32_t columns = 1);
    // Valid when done, until the next begin.
    [[nodiscard]] std::span<const raw_waypoint> route() const noexcept { return straightened_ ? out_ : raw_; }
    [[nodiscard]] bool straightened() const noexcept { return straightened_; }
    void release() noexcept;
    [[nodiscard]] std::size_t storage_bytes() const noexcept;

  private:
    enum class line : uint8_t { centre, plus, minus };

    [[nodiscard]] bool feet_of(const raw_waypoint& waypoint, khaoz_nav_vector& feet) const noexcept;
    [[nodiscard]] bool mandatory(std::size_t index) const noexcept;
    void start_anchor() noexcept;
    void select_candidate() noexcept;
    void test_candidate();
    void start_guard(line side, khaoz_nav_vector from, khaoz_nav_vector to);
    [[nodiscard]] uint32_t test_segment(uint32_t columns);
    void start_sides();
    void accept_candidate() noexcept;
    void keep_anchor();

    view view_;
    khaoz_nav_vector start_{};
    int32_t start_layer_{};
    std::span<const raw_waypoint> raw_;
    std::vector<raw_waypoint> kept_, out_;
    std::optional<segment_request> guard_;
    std::size_t validation_{}, best_{}, candidate_{}, copied_{};
    // The anchor before the first waypoint is the query's start.
    std::size_t next_anchor_{};
    khaoz_nav_vector anchor_feet_{}, candidate_feet_{};
    double offset_x_{}, offset_z_{};
    int32_t anchor_layer_{};
    straighten_operation next_{straighten_operation::done};
    line line_{};
    bool anchor_known_{}, straightened_{};
};

} // namespace khaoz::worlddata::nav
