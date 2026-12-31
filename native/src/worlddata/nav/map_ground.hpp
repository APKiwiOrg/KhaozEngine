#pragma once

#include "goal_cells.hpp"
#include "open_exits.hpp"
#include "plain_question.hpp"
#include "search_bound.hpp"
#include "search_question.hpp"
#include "search_topology.hpp"
#include "segment.hpp"

#include <tuple>

namespace khaoz::worlddata::nav {

class map_ground;

/// Picks the layer of a point, one layer at a time: by the nearest height in its column, else by the first band around
/// it, else by the nearest band.
class layer_probe {
  public:
    void begin() noexcept { *this = {}; }
    /// Returns whether the layer is picked.
    bool step(const map_ground& ground, khaoz_nav_vector point) noexcept;
    [[nodiscard]] int32_t level() const noexcept { return picked_; }

  private:
    enum class by : uint8_t { surface, band, center };

    by by_{};
    int32_t layer_{}, picked_{};
    float distance_{std::numeric_limits<float>::infinity()};
};

/// What a search asks about its ground, answered for a view of a whole map. The search is compiled for each such class,
/// so no question costs a call through a table.
class map_ground {
  public:
    using selection = view;
    using link_row = khaoz_nav_link;
    using level_probe = layer_probe;
    using plain_part = plain_question;
    using column_source = map_columns;
    static constexpr bool whole_map = true;

    /// Where the cells of one patch of the search find their facts.
    struct footing {
        const page* cells{};
        page_exclusions refusals{};
    };
    /// The cell that the search has open.
    struct stand {
        const page* cells{};
        page_exclusions refusals{};
        std::size_t offset{};
    };
    /// Goes through the cells of a small area.
    class area_walk {
      public:
        area_walk() = default;
        explicit area_walk(std::span<const node> cells) noexcept : cells_(cells) {}
        [[nodiscard]] std::optional<node> next(uint64_t /*most*/, uint64_t& /*columns*/) noexcept {
            return over() ? std::nullopt : std::optional(cells_[next_++]);
        }
        [[nodiscard]] bool over() const noexcept { return next_ == cells_.size(); }

      private:
        std::span<const node> cells_;
        std::size_t next_{};
    };

    map_ground() = default;
    explicit map_ground(const view& chosen, float radius = 0.0F) noexcept { select(chosen, radius); }
    /// Only a plain map reads the radius.
    void select(const view& chosen, float radius) noexcept {
        view_ = chosen;
        columns_ = map_columns(owner());
        radius_ = radius;
        baked_ = owner().kind == map_kind::baked;
        plain_ = owner().kind == map_kind::plain;
    }
    /// Why this ground does not take a request, or ready.
    [[nodiscard]] search_state refusal(const search_request& request) const noexcept;
    [[nodiscard]] bool empty() const noexcept { return owner().layers.empty(); }
    [[nodiscard]] const map& owner() const noexcept { return *view_.owner; }
    [[nodiscard]] const view& selected() const noexcept { return view_; }
    [[nodiscard]] bool plain() const noexcept { return plain_; }
    /// Whether an answer waits for something that is not loaded.
    [[nodiscard]] static constexpr bool waits() noexcept { return false; }
    /// Forgets what the last question waited for.
    static constexpr void ask_again() noexcept {}
    /// Whether the columns count the cells of every layer.
    [[nodiscard]] bool one_frame() const noexcept { return !baked_ || shared_frame(); }

    // The ends of a question.

    /// Whether a point has only one level to lie on.
    [[nodiscard]] bool one_level(khaoz_nav_vector /*point*/) const noexcept { return owner().layers.size() == 1; }
    /// The open cell of a point on one level. A start must stay inside the grid.
    [[nodiscard]] std::optional<node> snapped(khaoz_nav_vector point, int32_t level, bool inside) const noexcept;
    /// The rings in which a plain map looks for the open cell nearest to a point.
    [[nodiscard]] endpoint_snap rings(khaoz_nav_vector point, int32_t level, float distance) const noexcept;
    [[nodiscard]] std::optional<node> nearest_open(khaoz_nav_vector point, int32_t level,
                                                   float distance) const noexcept;
    /// The cell in which a search from this start begins.
    [[nodiscard]] std::optional<node> searched_cell(node start) const noexcept;
    /// Whether chosen goal cells are taken as they are. Without columns their square is walked, as for any region.
    [[nodiscard]] bool lists_cells() const noexcept { return baked_; }
    [[nodiscard]] int32_t sheet_count() const noexcept { return static_cast<int32_t>(owner().layers.size()); }
    [[nodiscard]] goal_box region(int32_t sheet, khaoz_nav_vector anchor, float extent) const noexcept {
        return goal_bounds(grid({sheet, 0, 0}), anchor, extent);
    }
    /// Visits the open cells of one column of a sheet.
    template <class Visit> void for_open(node column, Visit visit) const {
        if (allowed(column))
            visit(column, feet(column));
    }
    /// Visits the open cells of a box row by row, a page at a time.
    template <class Visit> void for_open(int32_t sheet, const goal_box& box, Visit visit) const {
        const auto& layer = grid({sheet, 0, 0});
        for (int z = box.z0; z <= box.z1; ++z)
            for (int x = box.x0; x <= box.x1;) {
                const auto* page = layer.page_at(x, z);
                const int end = x + std::min(page_side - x % page_side, box.x1 - x + 1);
                const auto refusals = page ? view_.refusals_at(*page) : page_exclusions{};
                for (; page && x < end; ++x) {
                    const auto offset = page::offset(x, z);
                    const auto& state = page->cells[offset];
                    if (state.accepted && (!plain_ || state.passable(layer.grid.cell_size, radius_)) &&
                        !refusals.at(offset).cell)
                        visit(node{sheet, x, z}, layer.feet(x, z, state));
                }
                x = end;
            }
    }
    /// The order in which the columns of the sheets are visited.
    [[nodiscard]] static bool before(node a, node b) noexcept {
        return std::tie(a.layer, a.z, a.x) < std::tie(b.layer, b.z, b.x);
    }

    // A body between the cells.

    /// Whether a body is held to the captured columns at all.
    [[nodiscard]] bool footprints() const noexcept { return owner().columns.present(); }
    [[nodiscard]] const map_columns& columns() const noexcept { return columns_; }
    [[nodiscard]] const khaoz_nav_body& body() const noexcept { return owner().body; }
    /// The areas that a footprint keeps off.
    [[nodiscard]] uint32_t areas() const noexcept { return view_.areas; }
    [[nodiscard]] int32_t level_count(khaoz_nav_vector /*point*/) const noexcept { return sheet_count(); }
    [[nodiscard]] level_cell on_level(khaoz_nav_vector point, int32_t level) const noexcept {
        const auto& layer = grid({level, 0, 0});
        const auto at = layer.cell_of(point.x, point.z);
        if (!at)
            return {{}, std::numeric_limits<float>::quiet_NaN()};
        return {{level, at->x, at->z}, layer.cell(at->x, at->z).resting};
    }
    [[nodiscard]] bool accepted(node cell) const noexcept { return owner().cell(cell).accepted; }
    [[nodiscard]] cell_axes axes(node cell) const noexcept {
        const auto& frame = grid(cell).grid;
        return {{frame.origin_x, frame.cell_size}, {frame.origin_z, frame.cell_size}, {0, 0}};
    }
    /// Whether two cells are known to lie on different levels.
    [[nodiscard]] static bool apart(node a, node b) noexcept { return a.layer != b.layer; }
    [[nodiscard]] bool stair(node from, node to) const noexcept;
    /// The next cell of the same level, when a step or a stair leads there. The cells beside a diagonal are not asked.
    [[nodiscard]] std::optional<node> walked(node from, direction step) const noexcept;
    /// The feet of a body at rest on a waypoint. A closed cell and one without a height have none.
    [[nodiscard]] std::optional<khaoz_nav_vector> resting_feet(node cell, ground_point place) const noexcept;

    // Connected areas.

    [[nodiscard]] uint32_t area_of(node cell) const noexcept { return owner().topology->component(grid(cell), cell); }
    /// The cells of an area, or zero when it is too large to be gone through.
    [[nodiscard]] std::size_t small_area(uint32_t area) const noexcept {
        return owner().topology->members(area).size();
    }
    /// How many columns a walk looks at. Here the cells of each area are listed.
    [[nodiscard]] static constexpr uint64_t columns_of(uint32_t /*area*/) noexcept { return 0; }
    [[nodiscard]] area_walk walk(uint32_t area) const noexcept { return area_walk(owner().topology->members(area)); }

    // One cell.

    [[nodiscard]] bool allowed(node cell) const noexcept {
        const auto* layer = owner().layer_at(cell.layer);
        return layer && allowed_in(*layer, {cell.x, cell.z});
    }
    [[nodiscard]] khaoz_nav_vector feet(node cell) const noexcept { return grid(cell).feet(cell.x, cell.z); }
    /// Whether a distance to these feet is a number.
    [[nodiscard]] bool measurable(khaoz_nav_vector feet) const noexcept;
    [[nodiscard]] walking_price walking(node cell) const noexcept { return owner().bound->walking(cell.layer); }
    [[nodiscard]] bool shared_frame() const noexcept { return owner().bound->shared_frame(); }
    /// The lower bound of the price between two cells of a shared frame.
    [[nodiscard]] double steps_bound(node from, node to) const noexcept { return owner().bound->priority(from, to); }
    /// The lower bound of the price to the goal between grids of different frames.
    [[nodiscard]] double world_bound(node from, const search_goal& goal, khaoz_nav_vector first_member) const noexcept;

    // The open cell.

    [[nodiscard]] footing footing_at(node cell) const noexcept {
        const auto* page = grid(cell).page_at(cell.x, cell.z);
        return {page, page && view_.areas != 0 ? view_.refusals_at(*page) : page_exclusions{}};
    }
    [[nodiscard]] stand open(const footing& footing, node cell) const noexcept {
        return {footing.cells, footing.refusals, page::offset(cell.x, cell.z)};
    }
    [[nodiscard]] khaoz_nav_vector feet(const stand& at, node cell) const noexcept {
        return grid(cell).feet(cell.x, cell.z, at.cells ? at.cells->cells[at.offset] : cell_state{});
    }
    /// The directions in which a search leaves the open cell.
    [[nodiscard]] uint8_t exits(const stand& at, node cell) const noexcept {
        unsigned exits = at.cells ? at.cells->cells[at.offset].exits : 0;
        if (view_.areas != 0)
            exits &= ~unsigned{at.refusals.at(at.offset).exits};
        // A start can round into a blocked cell, and a plain search leaves it in every direction.
        else if (plain_ && !(at.cells && at.cells->cells[at.offset].accepted))
            exits = every_exit;
        if (exits == 0)
            return 0;
        const auto& layer = grid(cell);
        // An admitted exit certifies its target, but not for every radius. The footprint of a step covers the one at
        // its end, so an exit that no area refuses leads to no refused cell either.
        return open_exits(exits, !plain_, [&](unsigned to) {
            return allowed_in(layer, {cell.x + directions[to].x, cell.z + directions[to].z});
        });
    }
    [[nodiscard]] static node neighbour(const stand& /*at*/, node cell, std::size_t to) noexcept {
        return {cell.layer, cell.x + directions[to].x, cell.z + directions[to].z};
    }
    [[nodiscard]] static std::span<const link_row> links(const stand& at) noexcept {
        return at.cells ? at.cells->links_at(at.offset) : std::span<const link_row>{};
    }
    [[nodiscard]] static node target(node /*cell*/, const link_row& link) noexcept {
        return {link.to_layer, link.to_x, link.to_z};
    }
    [[nodiscard]] static float price(const link_row& link) noexcept { return link.cost; }
    [[nodiscard]] bool enters(const stand& at, node cell, const link_row& link) const noexcept {
        return allowed(target(cell, link)) &&
               (view_.areas == 0 ||
                !at.refusals.refuses_link(static_cast<std::size_t>(&link - at.cells->links.data())));
    }

  private:
    [[nodiscard]] const layer& grid(node cell) const noexcept { return *owner().layer_at(cell.layer); }
    [[nodiscard]] bool allowed_in(const layer& grid, direction cell) const noexcept {
        const auto* page = grid.page_at(cell.x, cell.z);
        if (!page)
            return false;
        const auto offset = page::offset(cell.x, cell.z);
        const auto& state = page->cells[offset];
        if (plain_)
            return state.passable(grid.grid.cell_size, radius_);
        return state.accepted && (view_.areas == 0 || !view_.refused(*page, offset).cell);
    }
    [[nodiscard]] std::optional<node> guarded_cell(khaoz_nav_vector point, int32_t layer) const noexcept;

    view view_;
    map_columns columns_;
    float radius_{};
    bool baked_{}, plain_{};
};

} // namespace khaoz::worlddata::nav
