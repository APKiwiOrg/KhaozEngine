#pragma once

#include "fp_test_environment.hpp"
#include "khaoz/khaoz_tiles.h"
#include "tiles_map_fixture.hpp"
#include "worlddata/tiles/pathfinder.hpp"
#include "worldstore_checks.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <vector>

#include <doctest/doctest.h>

namespace khaoz::test {

[[nodiscard]] inline map_input one_region(tiles::region_coord region, const std::vector<raw_flag>& flags = {}) {
    return {{{region, flat(1, flags)}}, {region}, 1};
}

/// Scratch arrays that grow on demand and never shrink. New elements hold a canary.
struct path_arrays {
    std::vector<std::int32_t> distances, queue, goal_cells;
    std::vector<std::uint8_t> parents;

    void grow(const tiles::path_requirements& sizes) {
        const auto extend = [](auto& values, std::size_t count) {
            values.resize(std::max(values.size(), count), std::uint8_t{canary});
        };
        extend(distances, sizes.distances);
        extend(parents, sizes.parents);
        extend(queue, sizes.queue);
        extend(goal_cells, sizes.goals);
    }

    bool operator==(const path_arrays&) const = default;
};

/// The records of one search. They borrow the goals of the search and each other.
struct wire_search {
    std::vector<khaoz_tiles_tile_coord> goals;
    khaoz_tiles_path_request request{};

    explicit wire_search(const tiles::path_request& search) {
        const auto tile = [](const tiles::tile_coord& at) { return khaoz_tiles_tile_coord{at.x, at.z, at.plane}; };
        for (const auto& goal : search.goals)
            goals.push_back(tile(goal));
        request.byte_size = static_cast<std::uint32_t>(sizeof(request));
        request.abi_version = khaoz_native_abi_version();
        request.goals = goals.empty() ? nullptr : goals.data();
        request.goal_count = static_cast<std::uint32_t>(goals.size());
        request.plane = search.plane;
        request.start = tile(search.start);
        request.goal = tile(search.goal);
        request.agent_size = search.agent_size;
        request.radius = search.radius;
        request.mode = static_cast<std::uint8_t>(search.mode == tiles::path_mode::ordered ? KHAOZ_TILES_PATH_ORDERED
                                                                                          : KHAOZ_TILES_PATH_SINGLE);
    }
    wire_search(const wire_search&) = delete;
    wire_search& operator=(const wire_search&) = delete;
};

struct find_answer {
    khaoz_status status;
    khaoz_tiles_path_requirements required;
    khaoz_tiles_path_result result;
    khaoz_tiles_product_outcome outcome;
    khaoz_tiles_refusal refusal;
};

struct read_answer {
    khaoz_status status;
    std::vector<khaoz_tiles_tile_coord> steps;
    khaoz_tiles_path_counts counts;
    khaoz_tiles_refusal refusal;
};

/// Arrays that a caller lends to the two path exports, which run under a hostile FP environment.
struct lent_scratch {
    path_arrays arrays;
    khaoz_tiles_path_workspace workspace{};

    lent_scratch() {
        workspace.byte_size = static_cast<std::uint32_t>(sizeof(workspace));
        workspace.abi_version = khaoz_native_abi_version();
    }
    lent_scratch(const lent_scratch&) = delete;
    lent_scratch& operator=(const lent_scratch&) = delete;

    void grow(const khaoz_tiles_path_requirements& sizes) {
        arrays.grow({sizes.distances, sizes.parents, sizes.queue, sizes.goal_cells});
        lend_all();
    }

    /// Names every element of every array.
    void lend_all() {
        const auto size = [](const auto& values) { return static_cast<std::uint32_t>(values.size()); };
        workspace.distances = arrays.distances.data();
        workspace.parents = arrays.parents.data();
        workspace.queue = arrays.queue.data();
        workspace.goal_cells = arrays.goal_cells.data();
        workspace.distance_capacity = size(arrays.distances);
        workspace.parent_capacity = size(arrays.parents);
        workspace.queue_capacity = size(arrays.queue);
        workspace.goal_cell_capacity = size(arrays.goal_cells);
    }

    find_answer find(khaoz_worldstore_token lease, const khaoz_tiles_read_context& context,
                     const khaoz_tiles_path_request& request) {
        find_answer answer;
        dirty(answer);
        answer.status = with_hostile_fp([&] {
            return khaoz_tiles_find_path(lease, &context, &request, &workspace, &answer.required, &answer.result,
                                         &answer.outcome, &answer.refusal);
        });
        return answer;
    }

    /// Sizes the search first and grows the arrays to it.
    find_answer grow_and_find(khaoz_worldstore_token lease, const khaoz_tiles_read_context& context,
                              const khaoz_tiles_path_request& request) {
        auto answer = find(lease, context, request);
        if (answer.status == KHAOZ_ERROR_INSUFFICIENT_CAPACITY) {
            grow(answer.required);
            answer = find(lease, context, request);
        }
        REQUIRE(answer.status == KHAOZ_OK);
        REQUIRE(all_zero(answer.refusal));
        return answer;
    }

    /// Reads into `room` canary steps.
    [[nodiscard]] read_answer read(const khaoz_tiles_path_result& result, std::uint32_t room) const {
        read_answer answer;
        dirty(answer.status, answer.counts, answer.refusal);
        answer.steps.resize(room);
        if (room != 0)
            std::memset(answer.steps.data(), canary, room * sizeof(khaoz_tiles_tile_coord));
        const khaoz_tiles_path_buffers buffers{answer.steps.data(), room, 0};
        answer.status = with_hostile_fp(
            [&] { return khaoz_tiles_read_path(&workspace, &result, &buffers, &answer.counts, &answer.refusal); });
        return answer;
    }
};

} // namespace khaoz::test
