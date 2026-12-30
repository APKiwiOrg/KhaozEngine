#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "worlddata/nav/footprint_geometry.hpp"
#include "worlddata/nav/ground_handles.hpp"
#include "worlddata/nav/map_admission.hpp"
#include "worlddata/nav/route_handles.hpp"
#include "worldstore_tokens.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <limits>

namespace khaoz::worlddata::nav {
namespace {
token_table<route_query, token_kind::nav_search> searches;
}

khaoz_status acquire_search(khaoz_worldstore_token token, std::shared_ptr<route_query>& held) {
    return searches.acquire(token, held);
}
} // namespace khaoz::worlddata::nav

namespace {
using namespace khaoz::worlddata::nav;

// Only the call that claimed a query may touch it. A query left running by an error gives its question up.
class claim {
  public:
    explicit claim(route_query& query) noexcept : query_(query.claim() ? &query : nullptr) {}
    claim(const claim&) = delete;
    claim& operator=(const claim&) = delete;
    ~claim() {
        if (query_) {
            if (failed_)
                query_->abandon();
            query_->unclaim();
        }
    }
    [[nodiscard]] bool held() const noexcept { return query_ != nullptr; }
    void succeeded() noexcept { failed_ = false; }

  private:
    route_query* query_;
    bool failed_{true};
};

bool valid_batch_spans(const khaoz_nav_batch& batch, output_range stands) noexcept {
    const std::array ranges{output_range(&batch),
                            output_range(batch.answers, batch.question_count),
                            output_range(batch.waypoints, batch.waypoint_capacity),
                            stands,
                            output_range(batch.questions, batch.question_count),
                            output_range(batch.cells, batch.cell_count)};
    // The first four are written, so none of them may overlap anything.
    for (std::size_t i = 0; i < ranges.size(); ++i) {
        if (!ranges[i].valid)
            return false;
        for (std::size_t j = 0; j < std::min<std::size_t>(i, 4); ++j)
            if (ranges[i].intersects(ranges[j]))
                return false;
    }
    return true;
}

search_goal read_goal(const khaoz_nav_goal& source) noexcept {
    search_goal goal{};
    goal.kind = static_cast<goal_kind>(source.kind);
    goal.anchor = source.anchor;
    goal.target = source.target;
    goal.half_extents = source.target_half_extents;
    goal.extent = source.extent;
    goal.range = source.range;
    goal.target_radius = source.target_radius;
    goal.target_half_height = source.target_half_height;
    goal.body_radius = source.body_radius;
    goal.body_half_height = source.body_half_height;
    goal.yaw_cosine = source.yaw_cosine;
    goal.yaw_sine = source.yaw_sine;
    return goal;
}

// Without columns every region needs heights on all layers and a square that bounds the goal.
bool valid_region(const map& owner, const khaoz_nav_goal& goal) noexcept {
    return finite(goal.anchor) && std::isfinite(goal.extent) && goal.extent >= 0.0F &&
           std::ranges::all_of(owner.layers, &layer::has_surfaces);
}

/// Why a view does not take a question, whatever its goal holds.
khaoz_nav_reason refusal_on(const view& selected, const khaoz_nav_question& asked) noexcept {
    const auto& owner = *selected.owner;
    const auto& goal = asked.goal;
    const bool baked = owner.kind == map_kind::baked;
    if (baked ? !owner.bound->shared_frame() : asked.straighten != 0)
        return KHAOZ_NAV_REASON_MAP;
    if (owner.kind != map_kind::plain && asked.radius != static_cast<float>(owner.body.radius))
        return KHAOZ_NAV_REASON_RADIUS;
    const bool known = goal.kind <= KHAOZ_NAV_GOAL_CELLS;
    return known && (baked || goal.kind == KHAOZ_NAV_GOAL_POINT || valid_region(owner, goal)) ? KHAOZ_NAV_REASON_NONE
                                                                                              : KHAOZ_NAV_REASON_GOAL;
}

khaoz_nav_reason refusal_on(const world_view& selected, const khaoz_nav_question& asked) noexcept {
    const auto& body = selected.owner->identity().bodies[selected.body].numbers;
    if (asked.radius != static_cast<float>(body.radius))
        return KHAOZ_NAV_REASON_RADIUS;
    return asked.goal.kind <= KHAOZ_NAV_GOAL_CELLS ? KHAOZ_NAV_REASON_NONE : KHAOZ_NAV_REASON_GOAL;
}

template <class Selection>
khaoz_nav_reason start_on(const Selection& selected, route_query& query, const khaoz_nav_batch& batch,
                          const khaoz_nav_question& asked) {
    if (const auto reason = refusal_on(selected, asked); reason != KHAOZ_NAV_REASON_NONE)
        return reason;
    const auto& goal = asked.goal;
    route_question question{
        {asked.start, read_goal(goal), asked.cell_limit, asked.walk_only != 0, asked.radius, asked.snap_radius},
        {},
        asked.straighten != 0};
    if (goal.kind == KHAOZ_NAV_GOAL_CELLS) {
        if (goal.first_cell > batch.cell_count || goal.cell_count > batch.cell_count - goal.first_cell)
            return KHAOZ_NAV_REASON_CELLS;
        if (goal.cell_count != 0)
            question.cells = {batch.cells + goal.first_cell, goal.cell_count};
    } else if (goal.kind != KHAOZ_NAV_GOAL_POINT && !valid_goal(question.search.goal)) {
        // A point goal that is not finite is not admitted, which answers unreachable.
        return KHAOZ_NAV_REASON_GOAL;
    }
    query.begin(selected, question);
    return KHAOZ_NAV_REASON_NONE;
}

khaoz_nav_reason start_question(route_query& query, const khaoz_nav_batch& batch, const khaoz_nav_question& asked) {
    if (std::shared_ptr<const view> map; acquire_view(asked.view, map) == KHAOZ_OK)
        return start_on(*map, query, batch, asked);
    if (std::shared_ptr<const world_view> world; acquire_world(asked.view, world) == KHAOZ_OK)
        return start_on(*world, query, batch, asked);
    return KHAOZ_NAV_REASON_VIEW;
}

khaoz_nav_answer refusal(khaoz_nav_reason reason) noexcept {
    khaoz_nav_answer answer{};
    answer.state = KHAOZ_NAV_STATE_REFUSED;
    answer.reason = reason;
    return answer;
}

uint32_t waypoint_kind(incoming_edge edge) noexcept {
    if (edge == incoming_edge::hop)
        return KHAOZ_NAV_WAYPOINT_HOP;
    return edge == incoming_edge::drop ? KHAOZ_NAV_WAYPOINT_DROP : KHAOZ_NAV_WAYPOINT_WALK;
}

/// Where the routes of a batch go, and how much of it they have taken.
struct route_room {
    khaoz_nav_waypoint_stand* stands;
    uint32_t written{};
    uint64_t needed{};
};

// Puts a finished route into the answer, and into the buffer when it fits. A route that does not stays in the query.
khaoz_nav_answer deliver(route_query& query, const khaoz_nav_batch& batch, route_room& used) noexcept {
    const auto& found = query.result();
    khaoz_nav_answer answer{};
    answer.price = found.price;
    answer.expanded_cells = found.expanded;
    answer.raw_waypoint_count = found.raw_count;
    answer.waypoint_count = static_cast<uint32_t>(found.route.size());
    answer.status = static_cast<uint8_t>(found.status);
    answer.straightened = static_cast<uint8_t>(found.straightened);
    answer.certified = static_cast<uint8_t>(found.certified);
    used.needed += found.route.size();
    if (found.route.size() > batch.waypoint_capacity - used.written) {
        answer.state = KHAOZ_NAV_STATE_ROUTE_ROOM;
        return answer;
    }
    answer.state = KHAOZ_NAV_STATE_READY;
    answer.first_waypoint = used.written;
    for (const auto& step : found.route) {
        const auto [layer, x, z] = step.cell;
        if (used.stands)
            used.stands[used.written] = {
                {x, z, query.in_world() ? static_cast<uint32_t>(layer) : uint32_t{KHAOZ_NAV_NO_RANK}}, step.new_level};
        batch.waypoints[used.written++] = {step.x, step.z, layer, waypoint_kind(step.incoming)};
    }
    query.abandon();
    return answer;
}

khaoz_nav_answer ask(const khaoz_nav_batch& batch, const khaoz_nav_question& asked, route_room& used) {
    std::shared_ptr<route_query> query;
    if (acquire_search(asked.search, query) != KHAOZ_OK)
        return refusal(KHAOZ_NAV_REASON_SEARCH);
    claim owned(*query);
    if (!owned.held())
        return refusal(KHAOZ_NAV_REASON_SEARCH_BUSY);
    khaoz_nav_reason reason = KHAOZ_NAV_REASON_NONE;
    if (asked.resume > 1 || asked.walk_only > 1 || asked.straighten > 1 || asked.reserved != 0 ||
        (asked.resume == 0 && std::ranges::any_of(asked.goal.reserved, [](uint8_t byte) { return byte != 0; })))
        reason = KHAOZ_NAV_REASON_QUESTION;
    else if (asked.resume == 0)
        reason = start_question(*query, batch, asked);
    else if (query->state() == route_state::idle)
        reason = KHAOZ_NAV_REASON_NOTHING_TO_RESUME;
    if (reason != KHAOZ_NAV_REASON_NONE) {
        owned.succeeded();
        return refusal(reason);
    }

    const auto spent = query->run(asked.work_limit);
    khaoz_nav_answer answer{};
    switch (query->state()) {
    case route_state::running:
        answer.state = KHAOZ_NAV_STATE_WORK_LIMIT;
        break;
    case route_state::finished:
        answer = deliver(*query, batch, used);
        break;
    case route_state::invalid_goal:
        answer = refusal(KHAOZ_NAV_REASON_GOAL);
        query->abandon();
        break;
    case route_state::missing_block:
        answer = refusal(KHAOZ_NAV_REASON_BLOCK);
        query->abandon();
        break;
    case route_state::invalid_cells:
    case route_state::idle:
        answer = refusal(KHAOZ_NAV_REASON_CELLS);
        query->abandon();
        break;
    }
    answer.work_spent = spent;
    owned.succeeded();
    return answer;
}

khaoz_status find_paths(khaoz_nav_batch* batch, khaoz_nav_waypoint_stand* stands, bool with_stands) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (const auto status = khaoz::worlddata::tiles::check_descriptor(batch); status != KHAOZ_OK)
            return status;
        if (!valid_batch_spans(*batch, output_range(stands, with_stands ? batch->waypoint_capacity : 0)))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        batch->waypoints_needed = 0;
        route_room used{stands};
        for (uint32_t i = 0; i < batch->question_count; ++i) {
            batch->answers[i] = ask(*batch, batch->questions[i], used);
            batch->waypoints_needed =
                static_cast<uint32_t>(std::min<uint64_t>(used.needed, std::numeric_limits<uint32_t>::max()));
        }
        return KHAOZ_OK;
    });
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_nav_search_create(khaoz_worldstore_token* search) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (!valid_span(search, 1))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        *search = 0;
        return searches.insert(std::make_shared<route_query>(), *search);
    });
}

khaoz_status KHAOZ_CALL khaoz_nav_search_release(khaoz_worldstore_token search) {
    return khaoz::abi::guard([&] { return khaoz::worlddata::nav::searches.erase(search); });
}

khaoz_status KHAOZ_CALL khaoz_nav_find_paths(khaoz_nav_batch* batch) { return find_paths(batch, nullptr, false); }

khaoz_status KHAOZ_CALL khaoz_nav_find_paths_on_stands(khaoz_nav_batch* batch, khaoz_nav_waypoint_stand* stands) {
    return find_paths(batch, stands, true);
}

khaoz_status KHAOZ_CALL khaoz_nav_find_starts(khaoz_worldstore_token token, const khaoz_nav_vector* feet,
                                              // NOLINTNEXTLINE(bugprone-easily-swappable-parameters): C ABI order.
                                              uint32_t count, float radius, float snap_radius, khaoz_nav_cell* cells,
                                              uint8_t* admitted) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array ranges{output_range(cells, count), output_range(admitted, count), output_range(feet, count)};
        if (!ranges[0].valid || !ranges[1].valid || !ranges[2].valid || ranges[0].intersects(ranges[1]) ||
            ranges[0].intersects(ranges[2]) || ranges[1].intersects(ranges[2]))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        return on_ground(token, radius, [&]<class Ground>(const Ground& ground) -> khaoz_status {
            if (ground.empty() || !ground.one_frame())
                return KHAOZ_ERROR_UNSUPPORTED;
            for (uint32_t i = 0; i < count; ++i) {
                ground.ask_again();
                const auto start = basic_search<Ground>::start_cell(ground, feet[i], snap_radius);
                cells[i] = start ? khaoz_nav_cell{start->layer, start->x, start->z, ground.feet(*start)}
                                 : khaoz_nav_cell{-1, -1, -1, {}};
                const bool stands = ground.footprints() ? admits(ground, feet[i]) : start.has_value();
                admitted[i] = verdict(ground, stands);
            }
            return KHAOZ_OK;
        });
    });
}
