#pragma once

#include "map_ground.hpp"
#include "search_workspace.hpp"
#include "world_ground.hpp"

namespace khaoz::worlddata::nav {

/// The search over every kind of ground. The ground answers what lies there, and everything else exists once: the ends,
/// the goals, the order of the open list, the prices, the limits, the slices and the way back.
template <class Ground> class basic_search {
  public:
    using workspace = basic_workspace<Ground>;
    using selection = typename Ground::selection;

    explicit basic_search(workspace& storage) noexcept : workspace_(storage) {}
    basic_search(const basic_search&) = delete;
    basic_search& operator=(const basic_search&) = delete;

    void begin(const selection& selected, const search_request& request);
    /// Spends from a quota of which the caller's earlier stages have already used spent_before.
    uint64_t run(uint64_t quota = 0, search_work* work = nullptr, uint64_t spent_before = 0);
    [[nodiscard]] search_result result() const noexcept;
    [[nodiscard]] int32_t start_layer() const noexcept { return start_.layer; }
    /// The cell in which a search from this request's start would start.
    [[nodiscard]] static std::optional<node> start_cell(const selection& selected,
                                                        const search_request& request) noexcept;

  private:
    using address = typename workspace::address;
    using cell_phase = typename workspace::cell_phase;
    enum class progress_use : uint8_t { certificate_start, certificate_node, search_start, popped_node };

    [[nodiscard]] khaoz_nav_vector endpoint() const noexcept {
        return endpoint_ == 0 ? request_.start : request_.goal.anchor;
    }
    void begin_endpoints();
    void probe_level();
    void begin_snap();
    [[nodiscard]] uint64_t snap(uint64_t most);
    void arrive(node cell);
    void member_box();
    void member();
    void add_member(node cell, khaoz_nav_vector feet);
    void begin_member_box();
    void next_member_box();
    void end_members();
    [[nodiscard]] bool next_chosen(node cell) noexcept;
    [[nodiscard]] bool lists_cells() const noexcept {
        return request_.goal.kind == goal_kind::cells && ground_.lists_cells();
    }

    // What only a point question of a plain map does.
    void begin_rings();
    [[nodiscard]] uint64_t snap_rings(uint64_t most);
    void look_at_goal();
    [[nodiscard]] uint64_t sight(uint64_t most);
    void go_straight();
    void begin_pull();
    [[nodiscard]] uint64_t pull(uint64_t most);
    [[nodiscard]] bool pulls() const noexcept {
        if constexpr (Ground::whole_map)
            return ground_.plain() && request_.goal.kind == goal_kind::point;
        else
            return false;
    }

    /// Whether the ground could not answer without a block that is not loaded. An operation asks before it changes
    /// anything, so it can be done again once the block is there.
    [[nodiscard]] bool waits() const noexcept {
        if constexpr (Ground::whole_map)
            return false;
        else
            return ground_.lacking().has_value();
    }

    void begin_certificate();
    void certificate_label();
    void begin_progress(khaoz_nav_vector feet, progress_use use);
    [[nodiscard]] uint64_t compare_progress(uint64_t most);
    void certificate_progress();
    /// Goes on to the next cell of the start's area. Returns how many columns it looked at.
    uint64_t walk_area(uint64_t most);
    void seed();
    void next_pop();
    void pop();
    void finish_pop();
    [[nodiscard]] uint64_t neighbors(uint64_t most);
    void link();
    void relax(node target, double price, incoming_edge edge);
    void improve(node target, address cell, double price, incoming_edge edge);
    void begin_route();
    void route_parent();
    void reverse();
    void begin_decode();
    void decode();
    void allocate();
    void copy();
    void finish(search_status status = search_status::unreachable) noexcept;
    void refuse(search_state reason) noexcept;

    [[nodiscard]] bool is_goal(node cell) const noexcept;
    [[nodiscard]] double priority(node cell) const noexcept;

    workspace& workspace_;
    Ground ground_;
    search_request request_{};
    search_result answer_{};
    search_phase phase_{search_phase::done};
    bool nan_members_{}, nan_progress_{};
    walking_price walking_{};
    typename Ground::plain_part plain_;
    typename Ground::level_probe probe_;
    std::array<int32_t, 2> levels_{};
    unsigned endpoint_{};
    node start_{}, member_cell_{};
    goal_box member_box_{}, member_bounds_{};
    typename Ground::area_walk walk_;
    uint32_t area_{};
    std::size_t member_index_{}, chosen_{}, progress_index_{};
    khaoz_nav_vector progress_feet_{};
    double progress_{}, start_progress_{}, closest_progress_{}, current_price_{};
    progress_use progress_use_{};

    address current_{}, closest_{}, route_cell_{};
    node current_node_{};
    typename Ground::stand stand_{};
    parent_index current_parent_{};
    unsigned direction_{};
    uint8_t exits_{};
    bool reached_{};
    std::span<const typename Ground::link_row> links_;
    std::size_t link_index_{}, waypoint_{};
};

using ground_search = basic_search<map_ground>;
using search_workspace = basic_workspace<map_ground>;
using world_search = basic_search<world_ground>;
using world_workspace = basic_workspace<world_ground>;

template <> void basic_search<map_ground>::begin_rings();
template <> uint64_t basic_search<map_ground>::snap_rings(uint64_t most);
template <> void basic_search<map_ground>::look_at_goal();
template <> uint64_t basic_search<map_ground>::sight(uint64_t most);
template <> void basic_search<map_ground>::go_straight();
template <> void basic_search<map_ground>::begin_pull();
template <> uint64_t basic_search<map_ground>::pull(uint64_t most);

extern template class basic_workspace<map_ground>;
extern template class basic_search<map_ground>;
extern template class basic_workspace<world_ground>;
extern template class basic_search<world_ground>;

} // namespace khaoz::worlddata::nav
