#pragma once

#include "segment.hpp"

#include <tuple>

namespace khaoz::worlddata::nav {

/// How far along each axis the nearest stand can lie from a body near an edge: up to one radius beyond it, one more
/// behind it, and what the columns round off on the way.
[[nodiscard]] constexpr double way_back_reach(double radius, double cell) noexcept { return 2.0 * radius + 1.5 * cell; }

/// The columns of a box one after the other, row by row.
struct box_scan {
    cell_box box;
    int x{}, z{};

    void begin(cell_box columns) noexcept {
        box = columns;
        x = columns.x0;
        z = columns.z0;
    }
    [[nodiscard]] bool done() const noexcept { return x > box.x1 || z > box.z1; }
    [[nodiscard]] direction at() const noexcept { return {x, z}; }
    void next() noexcept {
        if (++x > box.x1) {
            x = box.x0;
            ++z;
        }
    }
};

/// Finds the nearest stand to which a body that hangs over an edge can go back in a straight line. It is asked only
/// for feet that no stand admits.
template <class Ground> class way_back_request {
  public:
    enum class stage : uint8_t { edge, ground, around, rim, choose, stand, way, line, hidden, face, done };

    way_back_request(const Ground& ground, khaoz_nav_vector feet) noexcept;
    [[nodiscard]] operation next() const noexcept;
    /// What the next step works on. A step that waits for a block stays in its stage.
    [[nodiscard]] stage now() const noexcept { return stage_; }
    [[nodiscard]] std::optional<node> place() const noexcept { return place_; }
    void take_list() noexcept;
    // As the step of an endpoint.
    uint32_t step(uint32_t columns = 1) noexcept;

  private:
    using footprint = footprint_request<typename Ground::column_source>;
    using column = typename Ground::column_source::column;

    /// A column by the distance of its middle, counted from the edge of the ground.
    struct choice {
        double squared;
        int z, x;
        friend bool operator<(const choice& a, const choice& b) noexcept {
            return std::tie(a.squared, a.z, a.x) < std::tie(b.squared, b.z, b.x);
        }
    };

    /// A surface of a column, counted from the edge of the ground.
    struct floor_place {
        direction at;
        double height;
    };

    [[nodiscard]] uint32_t step_edge(uint32_t columns) noexcept;
    [[nodiscard]] uint32_t step_ground(uint32_t columns) noexcept;
    /// Goes on once the ground that carries the body is known. Like a step it returns what it took.
    [[nodiscard]] uint32_t leave_ground() noexcept;
    [[nodiscard]] uint32_t step_around(uint32_t columns) noexcept;
    [[nodiscard]] uint32_t step_rim(uint32_t columns) noexcept;
    [[nodiscard]] uint32_t step_stand(uint32_t columns) noexcept;
    [[nodiscard]] uint32_t step_way(uint32_t columns) noexcept;
    [[nodiscard]] uint32_t step_line() noexcept;
    [[nodiscard]] uint32_t step_hidden(uint32_t columns) noexcept;
    [[nodiscard]] uint32_t step_face(uint32_t columns) noexcept;
    /// The columns whose middle lies at most this far from a point along each axis.
    [[nodiscard]] cell_box near(khaoz_nav_vector at, double reach) const noexcept;
    void find_ground(bool near_edge) noexcept;
    void take_ground(direction at, double floor) noexcept;
    /// Whether two floors are the same ground, by the columns between them along one axis and then the other.
    [[nodiscard]] bool one_ground(const floor_place& a, const floor_place& b) noexcept;
    [[nodiscard]] bool joined(const floor_place& a, const floor_place& b, bool x_first) noexcept;
    /// Whether two floors lie on a slope that the bake walks near them, and not above and below an edge.
    [[nodiscard]] bool slopes(const floor_place& from, const floor_place& to) noexcept;
    [[nodiscard]] bool touched(direction at) const noexcept;
    [[nodiscard]] bool on_level(double height) const noexcept;
    /// Whether the ground that carries the body ends at a column, at a hole or a low edge. It counts within the radius
    /// and one column more.
    [[nodiscard]] bool ends_at(direction at) noexcept;
    /// Whether a column rises like a step from the crossed one or lies below an edge beside it.
    [[nodiscard]] bool is_face(direction at) noexcept;
    void find_choices() noexcept;
    void begin_choice() noexcept;
    void choose_row() noexcept;
    [[nodiscard]] uint32_t choose_stand() noexcept;
    void begin_line() noexcept;
    /// Takes the floor of a crossed column. False ends the way.
    [[nodiscard]] bool take_floor(const column& crossed) noexcept;
    void cross() noexcept;
    void finish(std::optional<node> place) noexcept;

    [[nodiscard]] khaoz_nav_vector middle(direction at, double height) const noexcept;
    /// The stand of a column on one of its floors.
    [[nodiscard]] std::optional<node> stand_on(direction at, const column& there, double floor) const noexcept;

    const Ground* ground_;
    khaoz_nav_vector feet_;
    stage stage_{stage::edge};
    cell_axes axes_{};
    footprint sweep_, centre_;
    endpoint_request<Ground> standing_;
    std::optional<node> place_;

    /// The ground that carries the body, once one is found.
    floor_place carrier_{};
    bool carried_{}, near_edge_{};

    box_scan scan_;
    /// How many columns the last look at one of them took, with those that it was compared with.
    uint32_t reads_{};
    cell_box box_;
    int row_{};
    /// Whether the places on the level of that ground are all tried, and now those a step higher or lower.
    bool other_level_{};
    bool picking_{};
    choice last_{-1.0, 0, 0}, chosen_{};
    node stand_{};
    khaoz_nav_vector resting_{};

    axis_crossings x_, z_;
    direction at_{}, from_{};
    double floor_{};
    /// Whether the line has met its first ground, and whether it came over the edge that holds the body before.
    bool on_floor_{}, over_edge_{};
    std::optional<double> crossed_floor_;
    std::optional<node> crossed_stand_;
};

/// The place to which a body that may not stand here goes back, or nothing. Nothing also when the ground then waits for
/// a block.
template <class Ground>
[[nodiscard]] std::optional<node> way_back(const Ground& ground, khaoz_nav_vector feet) noexcept;

/// Whether a step of a body on its way back leads on: it ends no farther from the place, close to the straight line
/// there and no more than a step of height down, and the place is then still the one to go back to, or another one is
/// that lies at least a centimetre nearer, or the place is a walk away. Never from where the body may stand.
template <class Ground> [[nodiscard]] bool steps_back(const Ground& ground, khaoz_nav_segment step) noexcept;

} // namespace khaoz::worlddata::nav
