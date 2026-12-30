#include "abi_guard.hpp"
#include "tiles_outputs.hpp"
#include "tiles_product_io.hpp"
#include "worlddata/tiles/movement.hpp"
#include "worlddata/tiles/pathfinder.hpp"
#include "worlddata/tiles/reach.hpp"

#include <algorithm>
#include <array>
#include <limits>

namespace {

using namespace khaoz::worlddata::tiles;

reach_footprint footprint_of(const khaoz_tiles_reach_question& question) noexcept {
    return {question.x, question.z, question.width, question.height};
}

khaoz_status check_call(const live_map* map, const khaoz_tiles_reach_call* call, const khaoz_tiles_reach_answer* answer,
                        const khaoz_tiles_path_needs* needs) noexcept {
    if (const auto status = check_descriptor(call); status != KHAOZ_OK)
        return status;
    const auto& question = call->question;
    const auto& scratch = call->scratch;
    if (call->reserved != 0 || scratch.reserved != 0 || scratch.clean_cells > scratch.cell_capacity ||
        question.kind > KHAOZ_TILES_REACH_NEAREST || question.reserved[0] != 0 || question.reserved[1] != 0)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const std::array ranges{output_range(map),
                            output_range(call),
                            output_range(answer),
                            output_range(needs),
                            output_range(call->anchors, call->anchor_capacity),
                            output_range(call->steps, call->step_capacity),
                            output_range(scratch.distances, scratch.cell_capacity),
                            output_range(scratch.parents, scratch.cell_capacity),
                            output_range(scratch.queue, scratch.cell_capacity),
                            output_range(scratch.goal_cells, scratch.goal_capacity)};
    for (std::size_t i = 0; i < ranges.size(); ++i) {
        if (!ranges[i].valid)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        for (std::size_t j = 0; j < i; ++j)
            if (ranges[i].intersects(ranges[j]))
                return KHAOZ_ERROR_INVALID_ARGUMENT;
    }
    return KHAOZ_OK;
}

/// The managed argument checks, in their order. A refused argument wins over anything about the target.
bool check_arguments(const khaoz_tiles_reach_question& question, product_outcome& outcome) noexcept {
    if (!check_size(question.agent_size, outcome))
        return false;
    if (question.kind != KHAOZ_TILES_REACH_NEAREST || (question.radius >= 1 && question.radius <= max_search_radius))
        return true;
    fail_argument(outcome, KHAOZ_TILES_PARAMETER_MAX_RADIUS);
    return false;
}

/// Whether the answer is already no before a tile of the target is read, as in the managed reach classes.
bool refused_early(const khaoz_tiles_reach_question& question, const reach_footprint& target) noexcept {
    const auto& from = question.from;
    if (question.kind != KHAOZ_TILES_REACH_ANCHORS && from.plane != question.plane)
        return true;
    if (question.kind == KHAOZ_TILES_REACH_CONTAINS && question.policy % 4 == 0 && question.agent_size > 1 &&
        overlaps_footprint(target, from.x, from.z, question.agent_size))
        return true;
    if (target.empty())
        return true;
    // Before any search, because a client can name a target that it has never seen.
    return question.kind == KHAOZ_TILES_REACH_NEAREST &&
           footprint_distance(target, from.x, from.z) > std::int64_t{question.radius} + question.agent_size;
}

/// The walk to the nearest of the anchors that the call already holds.
khaoz_status walk_to_anchor(const live_map::reading& map, khaoz_tiles_reach_call& call,
                            khaoz_tiles_reach_answer& answer, khaoz_tiles_path_needs& needs) {
    const auto& question = call.question;
    const auto count = answer.anchor_count;
    path_request window;
    window.plane = question.plane;
    window.start = {question.from.x, question.from.z, question.from.plane};
    window.radius = question.radius;
    product_outcome outcome;
    if (!check_window(window, outcome)) {
        answer.outcome = outcome_record(outcome);
        return KHAOZ_OK;
    }
    const auto sizes = path_sizes(question.radius, count);
    if (!sizes)
        return KHAOZ_ERROR_UNSUPPORTED;
    needs.cells = sizes->distances;
    if (count > call.anchor_capacity || sizes->distances > call.scratch.cell_capacity ||
        count > call.scratch.goal_capacity)
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;

    const khaoz_tiles_path_question ordered{question.from,   question.plane,           0, count, question.agent_size,
                                            question.radius, KHAOZ_TILES_PATH_ORDERED, {}};
    const std::span<const khaoz_tiles_tile_coord> goals(call.anchors, count);
    const auto plan = plan_live_path(ordered, goals);
    const auto found = find_live_path(map, plan, call.scratch, {call.steps, call.step_capacity});
    needs.steps = found.path.length;
    if (found.path.length > call.step_capacity)
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
    answer.expanded_cells = found.expanded_cells;
    answer.searches = found.searches;
    answer.found = static_cast<std::uint8_t>(found.reached);
    if (found.reached) {
        answer.step_count = found.path.length;
        answer.anchor = call.anchors[found.goal_index];
    }
    return KHAOZ_OK;
}

khaoz_status answer_reach(const live_map& owner, khaoz_tiles_reach_call& call, khaoz_tiles_reach_answer& answer,
                          khaoz_tiles_path_needs& needs) {
    const auto& question = call.question;
    product_outcome outcome;
    if (!check_arguments(question, outcome)) {
        answer.outcome = outcome_record(outcome);
        return KHAOZ_OK;
    }
    const auto target = footprint_of(question);
    if (refused_early(question, target))
        return KHAOZ_OK;
    if (!far_edges_fit(target)) {
        answer.far_edge = 1;
        return KHAOZ_OK;
    }

    const live_map::reading map(owner);
    const live_flag_plane flags(map, question.plane);
    const reach_rule rule(flags, target, question.agent_size, question.policy);
    if (question.kind == KHAOZ_TILES_REACH_CONTAINS) {
        answer.found = static_cast<std::uint8_t>(rule.contains(question.from.x, question.from.z));
        return KHAOZ_OK;
    }
    const auto count = rule.anchors(question.plane, {call.anchors, call.anchor_capacity});
    if (count > static_cast<std::uint64_t>(std::numeric_limits<std::int32_t>::max()))
        return KHAOZ_ERROR_UNSUPPORTED;
    answer.anchor_count = static_cast<std::uint32_t>(count);
    needs.goals = answer.anchor_count;
    if (question.kind == KHAOZ_TILES_REACH_NEAREST)
        return count == 0 ? KHAOZ_OK : walk_to_anchor(map, call, answer, needs);
    return count > call.anchor_capacity ? KHAOZ_ERROR_INSUFFICIENT_CAPACITY : KHAOZ_OK;
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_tiles_find_reach(const void* view, khaoz_tiles_reach_call* call,
                                               khaoz_tiles_reach_answer* answer, khaoz_tiles_path_needs* needs) {
    const auto* map = static_cast<const live_map*>(view);
    if (const auto status = check_call(map, call, answer, needs); status != KHAOZ_OK)
        return status;
    *answer = {};
    *needs = {};
    return khaoz::abi::guard([&] {
        const auto status = answer_reach(*map, *call, *answer, *needs);
        if (status != KHAOZ_OK)
            *answer = {};
        return status;
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_footprint_distance(const khaoz_tiles_reach_question* question, int64_t* distance) {
    const output_range input(question), reply(distance);
    if (!question || !distance || !input.valid || !reply.valid || input.intersects(reply))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    *distance = footprint_distance(footprint_of(*question), question->from.x, question->from.z);
    return KHAOZ_OK;
}
