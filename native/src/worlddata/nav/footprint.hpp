#pragma once

#include "map.hpp"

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
    void step() noexcept;

  private:
    void start() noexcept;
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
