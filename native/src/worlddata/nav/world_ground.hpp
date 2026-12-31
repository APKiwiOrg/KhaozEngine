#pragma once

#include "open_exits.hpp"
#include "route_blocks.hpp"
#include "search_bound.hpp"
#include "search_question.hpp"
#include "segment.hpp"
#include "world_area.hpp"
#include "world_columns.hpp"

#include <tuple>

namespace khaoz::worlddata::nav {

/// A list of loaded blocks as one body sees it, without some areas.
struct world_view {
    std::shared_ptr<const path_world> owner;
    uint32_t body{};
    uint32_t areas{};
    block_reads* reads{};
    std::shared_ptr<const class path_world_store> stream{};
    std::shared_ptr<class world_hold> pin{};
};

class world_ground;

/// Picks the stand of a point in its column: the nearest one, and the lower one of two at the same distance.
class rank_probe {
  public:
    void begin() noexcept { rank_ = 0; }
    bool step(const world_ground& ground, khaoz_nav_vector point) noexcept;
    [[nodiscard]] int32_t level() const noexcept { return rank_; }

  private:
    int32_t rank_{};
};

/// The questions of map_ground for a path world. The layer of a node holds the rank of a stand in its column.
class world_ground {
  public:
    using selection = world_view;
    using link_row = block_link;
    using level_probe = rank_probe;
    struct plain_part {};
    using column_source = world_columns;
    static constexpr bool whole_map = false;

    struct footing {
        const block_body* body{};
        const loaded_block* loaded{};
        bool guarded{}; ///< Whether the view refuses anything in this block.
        uint8_t rim{};  ///< The directions in which a block is closed for not being loaded.
        mutable bool observed{};
    };
    struct stand {
        const block_body* body{};
        uint32_t surface{};
        stand_place at{};
        bool noted{}, guarded{};
        bool leans{}; ///< Whether a step from here can touch a block that is closed for not being loaded.
    };
    using area_walk = world_area;

    world_ground() = default;
    explicit world_ground(const world_view& chosen, float radius = 0.0F) noexcept { select(chosen, radius); }
    void select(const world_view& chosen, float /*radius*/) noexcept {
        view_ = chosen;
        columns_ = world_columns(world(), view_.body, view_.reads);
        centers_ = world().centers();
        price_ = walking_prices(centers_.cell_size);
        closes_ = view_.reads && view_.reads->closes_missing() && world().has_rim();
    }
    void take_list(const world_view& chosen) noexcept { select(chosen, 0.0F); }
    [[nodiscard]] bool limited() const noexcept { return columns_.limited(); }
    [[nodiscard]] bool observe(std::span<const area_part> parts) const noexcept;
    [[nodiscard]] static search_state refusal(const search_request& request) noexcept;
    [[nodiscard]] static constexpr bool empty() noexcept { return false; }
    [[nodiscard]] const path_world& world() const noexcept { return *view_.owner; }
    [[nodiscard]] const world_view& selected() const noexcept { return view_; }
    /// The first block that an answer needed and did not find loaded.
    [[nodiscard]] std::optional<block_place> lacking() const noexcept { return columns_.lacking(); }
    [[nodiscard]] bool waits() const noexcept { return columns_.waits(); }
    void ask_again() const noexcept { columns_.ask_again(); }
    [[nodiscard]] static constexpr bool one_frame() noexcept { return true; }

    /// False while the block of the point is not loaded.
    [[nodiscard]] bool one_level(khaoz_nav_vector point) const noexcept;
    [[nodiscard]] uint8_t nearest_rank(khaoz_nav_vector point) const noexcept;
    /// A list only takes blocks whose cell centres lie in their own columns, so a start and a goal ask the same.
    [[nodiscard]] std::optional<node> snapped(khaoz_nav_vector point, int32_t rank, bool inside) const noexcept;
    [[nodiscard]] static std::optional<node> searched_cell(node start) noexcept { return start; }
    [[nodiscard]] static constexpr bool lists_cells() noexcept { return true; }
    [[nodiscard]] static constexpr int32_t sheet_count() noexcept { return 1; }
    [[nodiscard]] goal_box region(int32_t /*sheet*/, khaoz_nav_vector anchor, float extent) const noexcept {
        return world().region(anchor, extent);
    }
    /// The columns of a box whose centres lie in a square.
    [[nodiscard]] goal_box inside(goal_box box, khaoz_nav_vector anchor, float extent) const noexcept;
    [[nodiscard]] bool inside(node column, khaoz_nav_vector anchor, float extent) const noexcept {
        return in_square(center(column), anchor, extent);
    }
    /// A stand that no column has, in the middle of a goal that touches a block which is closed for not being loaded.
    [[nodiscard]] std::optional<node> closed_goal(const search_goal& goal) const noexcept;
    template <class Visit> void for_open(node column, Visit visit) const {
        const auto stands = static_cast<unsigned>(stand_count(column.x, column.z));
        for (unsigned rank = 0; rank < stands; ++rank)
            if (const node cell{static_cast<int32_t>(rank), column.x, column.z}; allowed(cell))
                visit(cell, feet(cell));
    }
    template <class Visit> void for_open(int32_t sheet, const goal_box& box, Visit visit) const {
        for (int z = box.z0; z <= box.z1 && !waits(); ++z)
            for (int x = box.x0; x <= box.x1 && !waits(); ++x)
                for_open({sheet, x, z}, visit);
    }
    [[nodiscard]] static bool before(node a, node b) noexcept {
        return std::tie(a.z, a.x, a.layer) < std::tie(b.z, b.x, b.layer);
    }

    [[nodiscard]] static constexpr bool footprints() noexcept { return true; }
    [[nodiscard]] const world_columns& columns() const noexcept { return columns_; }
    [[nodiscard]] const khaoz_nav_body& body() const noexcept { return columns_.body(); }
    [[nodiscard]] uint32_t areas() const noexcept { return view_.areas; }
    /// How many stands lie in the column of a point.
    [[nodiscard]] int32_t level_count(khaoz_nav_vector point) const noexcept;
    [[nodiscard]] level_cell on_level(khaoz_nav_vector point, int32_t rank) const noexcept;
    /// Whether a stand counts, which it does not when the body on it touches a block that is closed for not being
    /// loaded.
    [[nodiscard]] bool accepted(node cell) const noexcept { return steps_clear(cell, cell); }
    [[nodiscard]] cell_axes axes(node /*cell*/) const noexcept {
        const auto& extent = world().extent();
        return {{extent.min_x, extent.cell_size}, {extent.min_z, extent.cell_size}, world().first_column()};
    }
    /// Ranks of columns that do not touch say nothing about their levels, and a line then finds out on its way.
    [[nodiscard]] bool apart(node a, node b) const noexcept;
    [[nodiscard]] bool stair(node from, node to) const noexcept;
    [[nodiscard]] std::optional<node> walked(node from, direction step) const noexcept;
    [[nodiscard]] std::optional<khaoz_nav_vector> resting_feet(node cell, ground_point /*place*/) const noexcept {
        return feet(cell);
    }

    // A body at rest between the centres.

    /// Whether the stand is there.
    [[nodiscard]] bool has(node cell) const noexcept {
        return cell.layer >= 0 && cell.layer < stand_count(cell.x, cell.z);
    }
    /// The stand beside this one that a step, or else the lowest stair, joins with it in either direction.
    [[nodiscard]] std::optional<node> joined(node cell, direction step) const noexcept;
    /// The water sampled in a column, or minus infinity.
    [[nodiscard]] float water_height(direction column) const noexcept;

    [[nodiscard]] area_part area_of(node cell) const noexcept;

    [[nodiscard]] bool allowed(node cell) const noexcept;
    [[nodiscard]] khaoz_nav_vector feet(node cell) const noexcept;
    [[nodiscard]] static constexpr bool measurable(khaoz_nav_vector /*feet*/) noexcept { return true; }
    [[nodiscard]] walking_price walking(node /*cell*/) const noexcept { return price_; }
    /// No link costs less than its distance, so the walk over open ground bounds every price.
    [[nodiscard]] double steps_bound(node from, node to) const noexcept {
        return walked_span(price_, from.x - to.x, from.z - to.z);
    }

    /// A patch lies in one block. A block that is not loaded is only missed when one of its cells is opened.
    [[nodiscard]] footing footing_at(node cell) const noexcept {
        const auto* there = world().find(block_of(cell.x, cell.z));
        if (!there)
            return {};
        const auto& body = there->bodies[view_.body];
        return {&body, there, view_.areas != 0 && body.refuses(view_.areas), closes_ ? there->rim : uint8_t{0}};
    }
    [[nodiscard]] stand open(const footing& footing, node cell) const noexcept {
        if (!footing.observed) {
            if (!columns_.require(footing.loaded, cell.x, cell.z))
                return {};
            footing.observed = true;
        }
        const auto at = place_in_block(cell);
        const auto surface = footing.body->surface_of(at);
        return {footing.body,
                surface,
                at,
                footing.body->noted(surface),
                footing.guarded,
                footing.rim != 0 && (footing.rim & touched_from(at)) != 0};
    }
    [[nodiscard]] khaoz_nav_vector feet(const stand& at, node cell) const noexcept {
        const auto [x, z] = centers_.at(cell.x, cell.z);
        return {x, at.body->resting(at.surface), z};
    }
    [[nodiscard]] uint8_t exits(const stand& at, node cell) const noexcept {
        unsigned exits = at.body->steps(at.surface);
        if (at.guarded)
            exits &= ~unsigned{at.body->refused(at.surface, view_.areas).exits};
        if (exits == 0)
            return 0;
        exits = open_exits(exits, true, [&](unsigned to) {
            const auto rank = at.body->same_layer(at.surface, at.at, to);
            return rank != no_rank && (view_.areas == 0 || !refused(beside(cell, to, rank)));
        });
        // When a diagonal crosses only one border, opening its target also checks the companion's block.
        if (exits > orthogonal_exits && static_cast<unsigned>(at.at.x - 1) >= block_side - 2 &&
            static_cast<unsigned>(at.at.z - 1) >= block_side - 2)
            exits = loaded_corner(at.at, cell, exits);
        return at.leans ? supported(cell, exits) : static_cast<uint8_t>(exits);
    }
    /// Of the exits of a start's cell, those whose first line from the point itself stays clear too.
    [[nodiscard]] uint8_t first_steps(node cell, khaoz_nav_vector from, unsigned exits) const noexcept;
    /// Whether a body stays clear along a line of every block that is closed for not being loaded.
    [[nodiscard]] bool supported(khaoz_nav_segment line) const noexcept { return !closes_ || no_missing(line); }
    [[nodiscard]] static node neighbour(const stand& at, node cell, std::size_t to) noexcept {
        return beside(cell, to, at.noted ? at.body->same_layer(at.surface, at.at, to) : at.at.rank);
    }
    [[nodiscard]] static std::span<const link_row> links(const stand& at) noexcept {
        return at.body->links(at.surface);
    }
    [[nodiscard]] static node target(node cell, const link_row& link) noexcept {
        return {link.rank, cell.x + link.dx, cell.z + link.dz};
    }
    [[nodiscard]] static float price(const link_row& link) noexcept { return link.price; }
    /// The refusal of a link covers its landing too.
    [[nodiscard]] bool enters(const stand& at, node cell, const link_row& link) const noexcept {
        return (!at.guarded || !at.body->refuses_link(link, view_.areas)) && (!closes_ || lands(cell, link));
    }

  private:
    [[nodiscard]] std::optional<node> closed_point_goal(khaoz_nav_vector point) const noexcept;
    [[nodiscard]] uint8_t loaded_corner(stand_place at, node cell, unsigned exits) const noexcept;
    /// Of some exits, those on which the body and what a diagonal passes stay clear.
    [[nodiscard]] uint8_t supported(node cell, unsigned exits) const noexcept;
    [[nodiscard]] bool no_missing(khaoz_nav_segment line) const noexcept;
    [[nodiscard]] bool steps_clear(node from, node to) const noexcept {
        return !closes_ || no_missing({center(from), center(to)});
    }
    [[nodiscard]] bool lands(node cell, const link_row& link) const noexcept;
    /// The directions in which a step from here can touch another block.
    [[nodiscard]] unsigned touched_from(stand_place at) const noexcept;
    [[nodiscard]] khaoz_nav_vector center(node cell) const noexcept {
        const auto [x, z] = centers_.at(cell.x, cell.z);
        return {x, 0.0F, z};
    }
    [[nodiscard]] static node beside(node cell, std::size_t to, uint8_t rank) noexcept {
        return {rank, cell.x + directions[to].x, cell.z + directions[to].z};
    }
    [[nodiscard]] static stand_place place_in_block(node cell) noexcept {
        return {in_block_of(cell.x), in_block_of(cell.z), static_cast<uint8_t>(cell.layer)};
    }
    /// Zero for a column that is empty and for one whose block is lacking.
    [[nodiscard]] int32_t stand_count(int x, int z) const noexcept {
        const auto* body = columns_.body_at(x, z);
        return body ? static_cast<int32_t>(body->stand_count(in_block_of(x), in_block_of(z))) : 0;
    }
    /// Whether the areas close a stand that is there.
    [[nodiscard]] bool refused(node cell) const noexcept;

    world_view view_;
    world_columns columns_;
    column_centers centers_{};
    walking_price price_{};
    /// Whether a block that is not loaded has no ground for a stand or a footprint.
    bool closes_{};
};

} // namespace khaoz::worlddata::nav
