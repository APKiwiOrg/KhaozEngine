#pragma once

#include "goal_blocks.hpp"
#include "search.hpp"
#include "straightening.hpp"
#include "way_back.hpp"

#include <atomic>

namespace khaoz::worlddata::nav {

// The work kinds of a whole route: the counted search phases, then the endpoint and segment operations, then
// straightening. The sight and the pull of a plain map have no kind.
inline constexpr std::size_t endpoint_work = counted_phases;
inline constexpr std::size_t straightening_work = endpoint_work + static_cast<std::size_t>(operation::done);
inline constexpr std::size_t route_work_kinds =
    straightening_work + static_cast<std::size_t>(straighten_operation::segment);
using route_work = std::array<uint64_t, route_work_kinds>;

// The cells of a goal of cells come beside the request, as the caller holds them. The goal's own span is not read.
struct route_question {
    search_request search;
    std::span<const khaoz_nav_cell> cells;
    bool straighten;
};

enum class route_state : uint8_t {
    idle,
    running,
    finished,
    invalid_goal,
    invalid_cells,
    missing_block,
    changed,
    block_limit
};

struct route_result {
    search_status status{search_status::unreachable};
    double price{};
    uint32_t expanded{}, raw_count{};
    bool certified{};
    // A waypoint was dropped, by the straightening or by the pull of a plain map.
    bool straightened{};
    // The block that exists and is not loaded, when the state names one.
    block_place missing{};
    std::span<const raw_waypoint> route;
    bool used_closed{};
    /// The start lies near an edge, and the route begins with the stand that it goes back to.
    bool goes_back{};
};

// One question over one kind of ground: the admission of the start and of a point goal by the captured columns when the
// ground has them, the search and the straightening. It keeps its storage from one question to the next and its ground
// only while it computes.
template <class Ground> class ground_route {
  public:
    using selection = typename Ground::selection;

    // The goal is valid for the ground, and only one with columns straightens.
    void begin(const selection& selected, const route_question& question);
    // Turning on the closing of missing blocks starts the question again, because the steps so far did not ask for it.
    void take_list(const selection& selected, bool close_missing)
        requires(!Ground::whole_map);
    void invalidate() noexcept
        requires(!Ground::whole_map);
    [[nodiscard]] bool matches(const route_question& question) const noexcept
        requires(!Ground::whole_map);
    uint64_t run(uint64_t quota, route_work* meter);
    void abandon() noexcept;
    [[nodiscard]] route_state state() const noexcept { return state_; }
    [[nodiscard]] const route_result& result() const noexcept { return result_; }
    // Without the object itself.
    [[nodiscard]] std::size_t storage_bytes() const noexcept;

  private:
    enum class stage : uint8_t { admit_start, go_back, admit_goal, search, straighten, done };

    struct charge {
        uint32_t weight;
        std::size_t kind;
    };

    /// Takes operations of a request up to the limit. False when the question stops there.
    template <class Request> [[nodiscard]] bool take(Request& request, uint64_t limit, uint64_t& spent);
    [[nodiscard]] bool admit(endpoint_request<Ground>& endpoint, uint64_t limit, uint64_t& spent);
    [[nodiscard]] bool go_back(way_back_request<Ground>& back, uint64_t limit, uint64_t& spent);
    void leave_start();
    [[nodiscard]] bool search(basic_search<Ground>& search, uint64_t quota, uint64_t& spent);
    [[nodiscard]] bool straighten(uint64_t limit, uint64_t& spent);
    void pay(charge next, uint32_t count, uint64_t& spent) noexcept;
    // Stops a question whose current operation could not read a block.
    [[nodiscard]] bool waits() noexcept;
    void start(const selection& selected);
    void begin_search(const selection& selected, bool goal_closed = false);
    void finish(route_state state) noexcept;
    // Ends a question that has an answer. A route that touches a block which is not loaded waits for it.
    void answer() noexcept;
    void check_route() noexcept
        requires(!Ground::whole_map);

    [[no_unique_address]] std::conditional_t<Ground::whole_map, no_block_reads, block_reads> reads_;
    [[no_unique_address]] std::conditional_t<Ground::whole_map, no_block_reads, goal_blocks> chosen_from_;
    Ground ground_;
    basic_workspace<Ground> workspace_;
    std::optional<basic_search<Ground>> search_;
    std::optional<endpoint_request<Ground>> endpoint_;
    std::optional<way_back_request<Ground>> back_;
    /// Where a body near an edge goes back to before its route begins.
    std::optional<khaoz_nav_vector> place_;
    straightening<Ground> straightening_;
    std::vector<node> cells_;
    route_question question_{};
    route_result result_{};
    route_work* meter_{};
    stage stage_{stage::done};
    route_state state_{route_state::idle};
};

extern template class ground_route<map_ground>;
extern template class ground_route<world_ground>;

enum class route_entry : uint8_t { batch, streaming };

// One route query that stops at its quota and goes on, over a whole map or a path world. Each kind of ground has
// storage of its own, which the first question on it makes. It holds one question, so a new one gives up the other.
class route_query {
  public:
    route_query() = default;
    route_query(const route_query&) = delete;
    route_query& operator=(const route_query&) = delete;

    // False when another call is using this query.
    [[nodiscard]] bool claim() noexcept { return !claimed_.test_and_set(std::memory_order_acquire); }
    void unclaim() noexcept;

    void begin(const view& selected, const route_question& question);
    void begin(const world_view& selected, const route_question& question, route_entry entry = route_entry::streaming);
    [[nodiscard]] bool matches(const world_view& selected, const route_question& question) const noexcept;
    void take_list(const world_view& selected, bool close_missing);
    void try_evict_world(const class world_hold& held) noexcept;
    void acknowledge_change() noexcept { change_reported_ = true; }
    [[nodiscard]] const world_view& held_world() const noexcept { return held_world_; }
    // Spends whole operations up to the quota, the first one even when it is heavier. Zero runs to the end.
    uint64_t run(uint64_t quota);
    void abandon() noexcept;
    [[nodiscard]] route_state state() const noexcept;
    [[nodiscard]] const route_result& result() const noexcept;
    // Whether the question that it holds is on a path world.
    [[nodiscard]] bool in_world() const noexcept { return in_world_; }
    [[nodiscard]] bool streaming() const noexcept { return in_world_ && entry_ == route_entry::streaming; }

    void meter(route_work* work) noexcept { meter_ = work; }
    [[nodiscard]] std::size_t storage_bytes() const noexcept;

  private:
    void evict_world(const class world_hold& held) noexcept;
    /// A question that has to start over only keeps which world it asked.
    void drop_list() noexcept;

    std::atomic_flag claimed_;
    ground_route<map_ground> map_;
    std::unique_ptr<ground_route<world_ground>> world_;
    world_view held_world_;
    route_entry entry_{};
    bool in_world_{}, change_reported_{};
    route_work* meter_{};
};

} // namespace khaoz::worlddata::nav
