#pragma once

#include "nav_piece_judge.hpp"
#include "worlddata/nav/search.hpp"

namespace nav_test {

[[nodiscard]] inline bool same_bits(float a, float b) noexcept { return nav::same_bits(a, b); }

/// The path world of a whole map with every block loaded.
[[nodiscard]] std::shared_ptr<const nav::path_world> load(const cut_pieces& pieces);
/// What the squares of a path world have in common, with these squares alone.
[[nodiscard]] nav::world_identity identity_of(const cut_pieces& pieces);

/// How the answers of two searches differ. A route differs by a cell, a place, a kind, the price or the status.
struct answer_difference {
    bool route{}, expanded{}, certified{};
    /// Whether an end lay at the same distance from two stands, of which the path world takes the lower one.
    bool tied{};
};

/// Asks a whole map and its blocks the same question.
class world_judge {
  public:
    world_judge(whole_map map, std::shared_ptr<const nav::path_world> world, uint32_t body = 0);

    /// The stand of a cell of the map, as a column of the path world and a rank.
    [[nodiscard]] nav::node in_world(nav::node cell) const;
    [[nodiscard]] answer_difference compare(const nav::search_request& request, uint32_t areas = 0, uint64_t quota = 0);
    [[nodiscard]] const nav::search_result& whole() const noexcept { return whole_; }
    [[nodiscard]] const nav::search_result& blocks() const noexcept { return blocks_; }
    [[nodiscard]] const nav::map& map() const noexcept { return *map_.bodies[body_]->owner; }
    /// Moves a point that lies as far from one stand as from another to the lower one.
    [[nodiscard]] bool settle(khaoz_nav_vector& point) const;

  private:
    void ask(const nav::search_request& request, uint32_t areas, uint64_t quota);
    [[nodiscard]] bool same_route() const;

    whole_map map_;
    std::shared_ptr<const nav::path_world> world_;
    uint32_t body_;
    nav::search_workspace map_workspace_;
    nav::world_workspace world_workspace_;
    nav::ground_search map_search_{map_workspace_};
    nav::world_search world_search_{world_workspace_};
    nav::search_result whole_, blocks_;
    std::vector<nav::node> cells_;
};

} // namespace nav_test
