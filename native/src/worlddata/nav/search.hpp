#pragma once

#include "goal_cells.hpp"
#include "search_goal.hpp"
#include "search_workspace.hpp"

namespace khaoz::worlddata::nav {

enum class search_phase : uint8_t {
    layer,
    snap,
    member_box,
    member,
    certificate_label,
    certificate_progress,
    unused_wrap,
    seed,
    pop,
    search_progress,
    neighbor,
    link,
    parent,
    reverse,
    decode,
    allocate,
    copy,
    done
};

enum class search_status : uint8_t { complete, partial, unreachable };
enum class search_state : uint8_t { ready, work_limit, unsupported_frame, invalid_goal, invalid_start };

struct search_request {
    khaoz_nav_vector start;
    search_goal goal;
    uint32_t cell_limit;
    bool walk_only;
};

struct search_result {
    search_state state{};
    search_status status{search_status::unreachable};
    uint32_t expanded{};
    bool certified{};
    double price{};
    std::span<const raw_waypoint> route;
};

using search_work = std::array<uint64_t, static_cast<std::size_t>(search_phase::done)>;

class ground_search {
  public:
    explicit ground_search(search_workspace& workspace) noexcept : workspace_(workspace) {}
    ground_search(const ground_search&) = delete;
    ground_search& operator=(const ground_search&) = delete;

    void begin(const view& selected, const search_request& request);
    /// Spends from a quota of which the caller's earlier stages have already used spent_before.
    uint64_t run(uint64_t quota = 0, search_work* work = nullptr, uint64_t spent_before = 0);
    [[nodiscard]] search_result result() const noexcept;
    [[nodiscard]] int32_t start_layer() const noexcept { return start_.layer; }
    /// The cell in which a search from these feet would start. It gives up what the workspace held.
    [[nodiscard]] std::optional<node> start_cell(const view& selected, khaoz_nav_vector feet) noexcept;

  private:
    using address = search_workspace::address;
    enum class progress_use : uint8_t { certificate_start, certificate_node, search_start, popped_node };
    enum class layer_probe : uint8_t { surface, band, center };

    void begin_endpoints();
    void probe_layer();
    void next_endpoint();
    void snap();
    [[nodiscard]] std::optional<node> snapped(khaoz_nav_vector point, int32_t layer, bool inside) const noexcept;
    void member_box();
    void member();
    void add_member(node cell, khaoz_nav_vector feet);
    void begin_member_box();
    void next_member_box();
    void begin_certificate();
    void certificate_label();
    void begin_progress(node cell, progress_use use);
    void compare_progress(std::size_t operations);
    void certificate_progress();
    void seed();
    void next_pop();
    void pop();
    void finish_pop();
    void neighbor();
    void link();
    void relax(node target, double price, incoming_edge edge);
    void begin_route();
    void route_parent();
    void reverse();
    void begin_decode();
    void decode();
    void allocate();
    void copy();
    void finish(search_status status = search_status::unreachable) noexcept;
    void refuse(search_state reason) noexcept;

    [[nodiscard]] bool allowed(node cell) const noexcept;
    [[nodiscard]] bool is_goal(node cell) const noexcept;
    [[nodiscard]] double priority(node cell) const noexcept;
    [[nodiscard]] const layer& grid(node cell) const noexcept;
    [[nodiscard]] khaoz_nav_vector feet(node cell) const noexcept;

    search_workspace& workspace_;
    view view_;
    search_request request_{};
    search_result answer_{};
    search_phase phase_{search_phase::done};
    std::array<int32_t, 2> endpoint_layers_{};
    std::size_t layer_index_{};
    layer_probe layer_probe_{};
    float layer_distance_{};
    unsigned endpoint_{};
    node start_{}, member_cell_{};
    goal_box member_box_{}, member_bounds_{};
    std::span<const node> component_;
    uint32_t label_{};
    std::size_t member_index_{}, component_index_{}, progress_index_{};
    khaoz_nav_vector progress_feet_{};
    double progress_{}, start_progress_{}, closest_progress_{}, current_price_{};
    progress_use progress_use_{};

    address current_{}, closest_{}, route_cell_{};
    node current_node_{};
    parent_index current_parent_{};
    unsigned direction_{};
    uint8_t exits_{};
    bool reached_{};
    std::span<const khaoz_nav_link> links_;
    std::size_t link_index_{}, waypoint_{};
};

} // namespace khaoz::worlddata::nav
