#include "abi_guard.hpp"
#include "tiles_outputs.hpp"
#include "tiles_product_io.hpp"
#include "worlddata/tiles/pathfinder.hpp"

#include <algorithm>
#include <array>
#include <limits>

namespace {

using namespace khaoz::worlddata::tiles;

khaoz_status check_batch(const live_map* map, const khaoz_tiles_path_batch* batch,
                         khaoz_tiles_path_needs* needs) noexcept {
    if (const auto status = check_descriptor(batch); status != KHAOZ_OK)
        return status;
    const auto& scratch = batch->scratch;
    if (batch->reserved != 0 || scratch.reserved != 0 || scratch.clean_cells > scratch.cell_capacity)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const std::array ranges{output_range(map),
                            output_range(batch),
                            output_range(needs),
                            output_range(batch->questions, batch->question_count),
                            output_range(batch->goals, batch->goal_count),
                            output_range(batch->answers, batch->question_count),
                            output_range(batch->steps, batch->step_capacity),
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

khaoz_status search_batch(const live_map::reading& map, khaoz_tiles_path_batch& batch, khaoz_tiles_path_needs& needs) {
    const std::span goals(batch.goals, batch.goal_count);
    const std::span answers(batch.answers, batch.question_count);
    const std::span steps(batch.steps, batch.step_capacity);
    std::uint64_t steps_needed = 0;
    bool short_scratch = false;
    for (std::size_t i = 0; i < answers.size(); ++i) {
        const auto plan = plan_live_path(batch.questions[i], goals);
        auto& answer = answers[i];
        answer = {};
        if (plan.outcome.failed()) {
            answer.outcome = outcome_record(plan.outcome);
            continue;
        }
        needs.cells = std::max(needs.cells, plan.sizes.distances);
        needs.goals = std::max(needs.goals, plan.sizes.goals);
        if (plan.sizes.distances > batch.scratch.cell_capacity || plan.sizes.goals > batch.scratch.goal_capacity) {
            short_scratch = true;
            continue;
        }
        const auto room = steps_needed < steps.size() ? steps.subspan(static_cast<std::size_t>(steps_needed))
                                                      : std::span<khaoz_tiles_tile_coord>{};
        const auto found = find_live_path(map, plan, batch.scratch, room);
        answer.first_step = static_cast<std::uint32_t>(steps_needed);
        answer.step_count = found.path.length;
        answer.expanded_cells = found.expanded_cells;
        answer.goal_index = found.goal_index;
        answer.searches = found.searches;
        answer.reached = static_cast<std::uint8_t>(found.reached);
        steps_needed += found.path.length;
    }
    if (steps_needed > std::numeric_limits<std::uint32_t>::max()) {
        std::ranges::fill(answers, khaoz_tiles_path_answer{});
        return KHAOZ_ERROR_UNSUPPORTED;
    }
    needs.steps = short_scratch ? 0 : static_cast<std::uint32_t>(steps_needed);
    if (short_scratch || steps_needed > batch.step_capacity) {
        std::ranges::fill(answers, khaoz_tiles_path_answer{});
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
    }
    return KHAOZ_OK;
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_tiles_find_paths(const void* view, khaoz_tiles_path_batch* batch,
                                               khaoz_tiles_path_needs* needs) {
    const auto* map = static_cast<const live_map*>(view);
    if (const auto status = check_batch(map, batch, needs); status != KHAOZ_OK)
        return status;
    *needs = {};
    return khaoz::abi::guard([&] {
        const live_map::reading hold(*map);
        return search_batch(hold, *batch, *needs);
    });
}
