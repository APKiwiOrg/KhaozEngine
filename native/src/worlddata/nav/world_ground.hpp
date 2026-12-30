#pragma once

#include "open_exits.hpp"
#include "path_world.hpp"
#include "search_bound.hpp"
#include "search_question.hpp"

#include <tuple>

namespace khaoz::worlddata::nav {

/// A list of loaded blocks as one body sees it, without some areas.
struct world_view {
    std::shared_ptr<const path_world> owner;
    uint32_t body{};
    uint32_t areas{};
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

/// The questions of map_ground, answered for a path world. A cell is a column with the rank of a stand in it, which the
/// node holds in place of a layer. An answer that needs a block that exists and is not loaded is left open, and lacking
/// then names the block.
class world_ground {
  public:
    using selection = world_view;
    using link_row = block_link;
    using level_probe = rank_probe;
    struct plain_part {};
    static constexpr bool whole_map = false;

    struct footing {
        const block_body* body{};
        bool guarded{}; ///< Whether the view refuses anything in this block.
    };
    struct stand {
        const block_body* body{};
        uint32_t surface{};
        stand_place at{};
        bool noted{}, guarded{};
    };
    /// Finds the cells of a small area, one column of its blocks at a time.
    class area_walk {
      public:
        area_walk() = default;
        area_walk(const world_view& view, uint32_t area) noexcept;
        /// Looks at no more than so many columns, and adds those that it took.
        [[nodiscard]] std::optional<node> next(uint64_t most, uint64_t& columns) noexcept;
        [[nodiscard]] bool over() const noexcept { return body_ == nullptr; }

      private:
        void enter(uint32_t part) noexcept;

        const path_world* world_{};
        const block_body* body_{};
        uint32_t index_{}, area_{}, part_{};
        direction first_{};
        std::size_t column_{};
        uint32_t surface_{}, end_{};
        uint8_t rank_{}, label_{};
    };

    void select(const world_view& chosen, const search_request& /*request*/) noexcept {
        view_ = chosen;
        centers_ = world().centers();
        price_ = walking_prices(centers_.cell_size);
        last_ = nullptr;
        lacking_.reset();
    }
    [[nodiscard]] static search_state refusal(const search_request& request) noexcept;
    [[nodiscard]] static constexpr bool empty() noexcept { return false; }
    [[nodiscard]] const path_world& world() const noexcept { return *view_.owner; }
    /// The first block that an answer needed and did not find loaded.
    [[nodiscard]] std::optional<block_place> lacking() const noexcept { return lacking_; }

    [[nodiscard]] static constexpr bool one_level() noexcept { return false; }
    [[nodiscard]] uint8_t nearest_rank(khaoz_nav_vector point) const noexcept;
    /// A list only takes blocks whose cell centres lie in their own columns, so a start and a goal ask the same.
    [[nodiscard]] std::optional<node> snapped(khaoz_nav_vector point, int32_t rank, bool inside) const noexcept;
    [[nodiscard]] static std::optional<node> searched_cell(node start) noexcept { return start; }
    [[nodiscard]] static constexpr bool lists_cells() noexcept { return true; }
    [[nodiscard]] static constexpr int32_t sheet_count() noexcept { return 1; }
    [[nodiscard]] goal_box region(int32_t /*sheet*/, khaoz_nav_vector anchor, float extent) const noexcept {
        return world().region(anchor, extent);
    }
    template <class Visit> void for_open(node column, Visit visit) const {
        const auto* body = body_at(column.x, column.z);
        const auto stands = body ? body->stand_count(in_block_of(column.x), in_block_of(column.z)) : 0;
        for (unsigned rank = 0; rank < stands; ++rank)
            if (const node cell{static_cast<int32_t>(rank), column.x, column.z}; allowed(cell))
                visit(cell, feet(cell));
    }
    [[nodiscard]] static bool before(node a, node b) noexcept {
        return std::tie(a.z, a.x, a.layer) < std::tie(b.z, b.x, b.layer);
    }

    [[nodiscard]] uint32_t area_of(node cell) const noexcept;
    [[nodiscard]] std::size_t small_area(uint32_t area) const noexcept {
        return world().areas(view_.body).small_area(area);
    }
    [[nodiscard]] area_walk walk(uint32_t area) const noexcept { return {view_, area}; }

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
        return {&body, view_.areas != 0 && body.refuses(view_.areas)};
    }
    [[nodiscard]] stand open(const footing& footing, node cell) const noexcept {
        if (!footing.body) {
            lacking_ = block_of(cell.x, cell.z);
            return {};
        }
        const stand_place at{in_block_of(cell.x), in_block_of(cell.z), static_cast<uint8_t>(cell.layer)};
        const auto surface = footing.body->surface_of(at);
        return {footing.body, surface, at, footing.body->noted(surface), footing.guarded};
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
        // A step says that its layer goes on there, and its footprint covers the one at its end. So only the cells
        // beside a diagonal are asked.
        return open_exits(exits, true, [&](unsigned to) {
            const auto rank = at.body->same_layer(at.surface, at.at, to);
            return rank != no_rank && (view_.areas == 0 || !refused(beside(cell, to, rank)));
        });
    }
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
    [[nodiscard]] bool enters(const stand& at, node /*cell*/, const link_row& link) const noexcept {
        return !at.guarded || !at.body->refuses_link(link, view_.areas);
    }

  private:
    [[nodiscard]] static node beside(node cell, std::size_t to, uint8_t rank) noexcept {
        return {rank, cell.x + directions[to].x, cell.z + directions[to].z};
    }
    /// Nothing for a column that is empty and for one whose block is lacking.
    [[nodiscard]] const block_body* body_at(int x, int z) const noexcept;
    /// Whether the areas close a stand that is there.
    [[nodiscard]] bool refused(node cell) const noexcept;

    world_view view_;
    column_centers centers_{};
    walking_price price_{};
    // A ground belongs to one search, so what it saw last needs no guard.
    mutable const loaded_block* last_{};
    mutable std::optional<block_place> lacking_;
};

} // namespace khaoz::worlddata::nav
