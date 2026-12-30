#pragma once

#include "search.hpp"
#include "straightening.hpp"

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

enum class route_state : uint8_t { idle, running, finished, invalid_goal, invalid_cells };

struct route_result {
    search_status status{search_status::unreachable};
    double price{};
    uint32_t expanded{}, raw_count{};
    bool certified{};
    // A waypoint was dropped, by the straightening or by the pull of a plain map.
    bool straightened{};
    std::span<const raw_waypoint> route;
};

// One route query that stops at its quota and goes on: the admission of the start and of a point goal by the captured
// columns when the map has them, the search and the straightening. It keeps its storage from one question to the next
// and its view only while it computes.
class route_query {
  public:
    route_query() = default;
    route_query(const route_query&) = delete;
    route_query& operator=(const route_query&) = delete;

    // False when another call is using this query.
    [[nodiscard]] bool claim() noexcept { return !claimed_.test_and_set(std::memory_order_acquire); }
    void unclaim() noexcept { claimed_.clear(std::memory_order_release); }

    // Gives up what the query held. The goal is valid for the map, and only a map with columns straightens.
    void begin(std::shared_ptr<const view> selected, const route_question& question);
    // Spends whole operations up to the quota, the first one even when it is heavier. Zero runs to the end.
    uint64_t run(uint64_t quota);
    void abandon() noexcept;
    [[nodiscard]] route_state state() const noexcept { return state_; }
    [[nodiscard]] const route_result& result() const noexcept { return result_; }

    void meter(route_work* work) noexcept { meter_ = work; }
    [[nodiscard]] std::size_t storage_bytes() const noexcept;

  private:
    enum class stage : uint8_t { admit_start, admit_goal, search, straighten, done };

    struct charge {
        uint32_t weight;
        std::size_t kind;
    };

    [[nodiscard]] bool admit(endpoint_request& endpoint, uint64_t limit, uint64_t& spent);
    [[nodiscard]] bool search(ground_search& search, uint64_t quota, uint64_t& spent);
    [[nodiscard]] bool straighten(uint64_t limit, uint64_t& spent);
    void pay(charge next, uint32_t count, uint64_t& spent) noexcept;
    void begin_search();
    void finish(route_state state) noexcept;

    std::atomic_flag claimed_;
    std::shared_ptr<const view> view_;
    search_workspace workspace_;
    std::optional<ground_search> search_;
    std::optional<endpoint_request> endpoint_;
    straightening straightening_;
    std::vector<node> cells_;
    route_question question_{};
    route_result result_{};
    route_work* meter_{};
    stage stage_{stage::done};
    route_state state_{route_state::idle};
};

} // namespace khaoz::worlddata::nav
