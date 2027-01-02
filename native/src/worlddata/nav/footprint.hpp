#pragma once

#include "map.hpp"

#include <algorithm>
#include <limits>
#include <optional>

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
    void set(khaoz_nav_segment sweep, const capture_extent& extent, double radius, cell_box bounds) noexcept;
    [[nodiscard]] column_span at(double bottom, int first, int last) const noexcept;

  private:
    double origin_x_{}, size_{};
    double start_x_{}, start_z_{}, dx_{}, dz_{}, strip_{};
};

/// What a footprint asks of a whole map: the body, how far the captured columns reach and what lies in one of them.
class map_columns {
  public:
    struct column {
        std::span<const khaoz_nav_surface> rows;

        [[nodiscard]] std::size_t size() const noexcept { return rows.size(); }
        [[nodiscard]] float height(std::size_t i) const noexcept { return rows[i].height; }
        [[nodiscard]] const khaoz_nav_surface& surface(std::size_t i) const noexcept { return rows[i]; }
    };

    map_columns() = default;
    explicit map_columns(const map& owner) noexcept : owner_(&owner) {}
    [[nodiscard]] bool present() const noexcept { return owner_->columns.present(); }
    [[nodiscard]] const khaoz_nav_body& body() const noexcept { return owner_->body; }
    [[nodiscard]] const capture_extent& extent() const noexcept { return owner_->columns; }
    /// How many columns lie along each axis.
    [[nodiscard]] direction size() const noexcept { return {owner_->columns.width, owner_->columns.height}; }
    /// A column, counted from the edge. It is empty beyond the last one.
    [[nodiscard]] column at(int x, int z) const noexcept { return {owner_->columns.column(x, z)}; }
    /// Reads the columns of one row one after the other.
    class row {
      public:
        void begin(const map_columns& columns, int z) noexcept {
            captured_ = &columns.owner_->columns;
            z_ = z;
        }
        [[nodiscard]] column at(int x) const noexcept { return {captured_->column(x, z_)}; }
        [[nodiscard]] static constexpr bool needs_read() noexcept { return false; }
        static constexpr void require(int /*x*/) noexcept {}
        [[nodiscard]] static constexpr bool closed() noexcept { return false; }

      private:
        const capture* captured_{};
        int z_{};
    };
    /// Whether an answer waits for something that is not loaded.
    [[nodiscard]] static constexpr bool waits() noexcept { return false; }

  private:
    const map* owner_{};
};

struct column_square;

/// Near an edge a body may also hang over a hole, and beside what blocks it where it comes no nearer to it.
enum class footprint_rule : uint8_t { full, exclusions, ignore_closed_blocks, near_edge };

/// Whether every column that a body touches on its way holds a surface for it, one operation at a time.
template <class Columns> class footprint_request {
  public:
    footprint_request(const Columns& columns, khaoz_nav_segment sweep, uint32_t areas,
                      footprint_rule rule = footprint_rule::full) noexcept;
    [[nodiscard]] operation next() const noexcept { return next_; }
    [[nodiscard]] bool accepted() const noexcept { return accepted_; }
    /// Asks about another way under the same rule. The block that the last one ended in is still at hand.
    void restart(khaoz_nav_segment sweep) noexcept {
        sweep_ = sweep;
        wider_ = 0.0;
        next_ = operation::segment_start;
    }
    /// Looks for a hole this much farther than the body reaches, wherever something else blocks it.
    void look_around(khaoz_nav_vector feet, double wider) noexcept {
        restart({feet, feet});
        wider_ = wider;
    }
    /// Whether the last way near an edge went over a hole.
    [[nodiscard]] bool over_hole() const noexcept { return over_hole_; }
    /// Whether each column of the last way near an edge has a surface for the body.
    [[nodiscard]] bool has_room() const noexcept {
        return accepted_ && !over_hole_ && nearest_ == std::numeric_limits<double>::infinity();
    }
    /// From now on no way may come nearer to what blocks the body than the last one did.
    void keep_distance() noexcept { kept_ = nearest_; }
    /// The height of the surface nearest to another one that fits the whole last way.
    [[nodiscard]] std::optional<double> floor_near(const typename Columns::column& column,
                                                   double height) const noexcept;
    /// Whether a column holds no ground for the body and nothing that stands in its way.
    [[nodiscard]] bool is_hole(const typename Columns::column& column) const noexcept;
    /// Begins in the block that another request on the same columns ended in.
    void begin_where(const footprint_request& other) noexcept { row_ = other.row_; }
    // Takes one operation, or up to that many columns of the current row. Returns how many it took. One that waits for
    // a column changes nothing and is not counted.
    uint32_t step(uint32_t columns = 1) noexcept;
    void take_list() noexcept {
        row_ = {};
        if (next_ == operation::footprint_column)
            row_.begin(*columns_, z_);
    }

  private:
    void start() noexcept;
    void widen() noexcept;
    [[nodiscard]] uint32_t step_columns(uint32_t count) noexcept;
    void finish_row() noexcept;
    void finish(bool accepted) noexcept;
    [[nodiscard]] bool accepts(const typename Columns::column& column) const noexcept;
    [[nodiscard]] bool fits(const khaoz_nav_surface& surface, double low, double high) const noexcept;
    /// Whether a column without a surface for the body does not stop it under this rule.
    [[nodiscard]] bool excused(const typename Columns::column& column, const column_square& square) noexcept;

    const Columns* columns_;
    khaoz_nav_segment sweep_;
    uint32_t areas_;
    footprint_rule rule_;
    operation next_{operation::segment_start};
    bool accepted_{}, over_hole_{};
    /// Squares of distances to what blocks the body: the one to keep, and the smallest one seen.
    double kept_{}, nearest_{};
    double wider_{};
    cell_box bounds_;
    footprint_rows rows_;
    typename Columns::row row_;
    int x_{}, z_{}, last_{};
    double low_y_{}, high_y_{}, bottom_{};
};

extern template class footprint_request<map_columns>;

[[nodiscard]] bool footprint_allows(const map& owner, khaoz_nav_segment sweep, uint32_t areas,
                                    footprint_rule rule = footprint_rule::full) noexcept;

} // namespace khaoz::worlddata::nav
