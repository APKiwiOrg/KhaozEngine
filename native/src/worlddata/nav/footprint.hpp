#pragma once

#include "map.hpp"

#include <algorithm>
#include <limits>

namespace khaoz::worlddata::nav {

enum class operation : uint8_t {
    endpoint_start,
    footprint_row,
    footprint_column,
    endpoint_layer,
    segment_start,
    cell_crossing,
    done
};

[[nodiscard]] constexpr uint32_t work_weight(operation op) noexcept {
    switch (op) {
    case operation::endpoint_start:
    case operation::segment_start:
    case operation::footprint_row:
        return 3;
    case operation::footprint_column:
        return 7;
    case operation::endpoint_layer:
        return 5;
    case operation::cell_crossing:
        return 6;
    case operation::done:
        return 0;
    }
    return 0;
}

// How many operations of one weight the limit still allows. The first one of a call runs even when it is heavier.
[[nodiscard]] constexpr uint32_t affordable(uint32_t weight, uint64_t limit, uint64_t spent) noexcept {
    const uint64_t count = spent < limit ? (limit - spent) / weight : 0;
    if (count == 0)
        return spent == 0 ? 1 : 0;
    return static_cast<uint32_t>(std::min<uint64_t>(count, std::numeric_limits<uint32_t>::max()));
}

struct cell_box {
    int x0{}, x1{}, z0{}, z1{};
};

struct column_span {
    int first, last;
};

class footprint_rows {
  public:
    void set(khaoz_nav_segment sweep, const capture& capture, double radius, cell_box bounds) noexcept;
    [[nodiscard]] column_span at(double bottom, int first, int last) const noexcept;

  private:
    double origin_x_{}, size_{};
    double start_x_{}, start_z_{}, dx_{}, dz_{}, strip_{};
};

enum class footprint_rule : uint8_t { full, exclusions };

class footprint_request {
  public:
    footprint_request(const map& owner, khaoz_nav_segment sweep, uint32_t areas,
                      footprint_rule rule = footprint_rule::full) noexcept;
    [[nodiscard]] operation next() const noexcept { return next_; }
    [[nodiscard]] bool accepted() const noexcept { return accepted_; }
    // Takes one operation, or up to that many columns of the current row. Returns how many it took.
    uint32_t step(uint32_t columns = 1) noexcept;

  private:
    void start() noexcept;
    [[nodiscard]] uint32_t step_columns(uint32_t count) noexcept;
    void finish_row() noexcept;
    void finish(bool accepted) noexcept;
    [[nodiscard]] bool accepts_column() const noexcept;

    const map* map_;
    khaoz_nav_segment sweep_;
    uint32_t areas_;
    footprint_rule rule_;
    operation next_{operation::segment_start};
    bool accepted_{};
    cell_box bounds_;
    footprint_rows rows_;
    int x_{}, z_{}, last_{};
    double low_y_{}, high_y_{}, bottom_{};
};

[[nodiscard]] bool footprint_allows(const map& owner, khaoz_nav_segment sweep, uint32_t areas,
                                    footprint_rule rule = footprint_rule::full) noexcept;

} // namespace khaoz::worlddata::nav
