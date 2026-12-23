#include "worlddata/tiles/pathfinder.hpp"

#include "common/fp_scope.hpp"
#include "tiles_format_replay.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_map_fixture.hpp"
#include "tiles_map_payload.hpp"
#include "tiles_outcome_rows.hpp"
#include "tiles_path_fixture.hpp"
#include "tiles_product_fixture.hpp"
#include "worlddata/tiles/movement.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <deque>
#include <functional>
#include <limits>
#include <optional>
#include <ostream>
#include <span>
#include <string_view>
#include <tuple>
#include <vector>

#include <doctest/doctest.h>

namespace {
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;
using khaoz::fp::FpScope;
using test::one_region;

constexpr auto lowest_tile = std::numeric_limits<std::int32_t>::min(),
               highest_tile = std::numeric_limits<std::int32_t>::max();

struct path_answer {
    path_result result;
    product_outcome outcome;
    std::vector<tile_coord> steps;
};

/// Caller-owned scratch that each search grows to what it needs.
class path_scratch : public test::path_arrays {
  public:
    path_workspace workspace;

    path_scratch() = default;
    path_scratch(const path_scratch&) = delete;
    path_scratch& operator=(const path_scratch&) = delete;

    void lend(const path_requirements& sizes) {
        grow(sizes);
        workspace.distances = distances;
        workspace.parents = parents;
        workspace.queue = queue;
        workspace.goal_cells = goal_cells;
    }

    /// Sizes a search, runs it and reads the walk back.
    path_answer search(const FpScope& scope, const collision_map_view& map, const path_request& request) {
        path_answer answer;
        path_requirements sizes;
        auto status = find_path(scope, map, request, workspace, sizes, answer.result, answer.outcome);
        if (status == KHAOZ_ERROR_INSUFFICIENT_CAPACITY) {
            lend(sizes);
            status = find_path(scope, map, request, workspace, sizes, answer.result, answer.outcome);
        }
        REQUIRE(status == KHAOZ_OK);
        if (answer.outcome.failed())
            return answer;
        answer.steps.resize(answer.result.path.length);
        REQUIRE(read_path(workspace, answer.result, answer.steps) == KHAOZ_OK);
        return answer;
    }
};

} // namespace

namespace khaoz::worlddata::tiles::trace {
namespace {

struct path_query {
    path_request request;
    std::vector<tile_coord> goals;
};

path_query read_query(row_reader& input, path_mode mode) {
    path_query query;
    query.request.mode = mode;
    query.request.start = read_tile(input);
    query.request.plane = integer(input);
    query.request.agent_size = integer(input);
    query.request.radius = integer(input);
    if (mode == path_mode::single) {
        query.request.goal = read_tile(input);
        return query;
    }
    for (auto count = input.word(); count != 0; --count)
        query.goals.push_back(read_tile(input));
    return query;
}

void add_path(manifest_frame& rows, const path_answer& answer, path_mode mode) {
    if (add_failure(rows, answer.outcome))
        return;
    const auto& [path, reached, goal_index, expanded, searches] = answer.result;
    const auto end = answer.steps.empty() ? tile_coord{path.start.x, path.start.z, path.plane} : answer.steps.back();
    REQUIRE(path.endpoint == plane_tile{end.x, end.z});
    rows.present_row(1, reached);
    rows.signed_word(2, mode == path_mode::ordered ? std::optional(goal_index) : std::nullopt);
    rows.signed_word(3, end.x);
    rows.signed_word(4, end.z);
    rows.signed_word(5, end.plane);
    rows.number(6, field_type::i64, std::optional(expanded));
    rows.number(7, field_type::i32, std::optional(searches));
    rows.number(8, field_type::u32, std::optional(static_cast<std::uint32_t>(answer.steps.size())));
    for (const auto& step : answer.steps) {
        rows.signed_word(9, step.x);
        rows.signed_word(10, step.z);
        rows.signed_word(11, step.plane);
    }
}

void add_sizes(manifest_frame& rows, const product_outcome& outcome, const path_requirements& sizes) {
    if (add_failure(rows, outcome))
        return;
    rows.number(1, field_type::u32, std::optional(sizes.distances));
    rows.number(2, field_type::u32, std::optional(sizes.parents));
    rows.number(3, field_type::u32, std::optional(sizes.queue));
    rows.number(4, field_type::u32, std::optional(sizes.goals));
}

/// What a search without any scratch asks for.
void size_path(const fp::FpScope& scope, const collision_map_view& map, const path_request& request,
               manifest_frame& rows) {
    path_workspace empty;
    path_requirements sizes;
    path_result result;
    product_outcome outcome;
    const auto status = find_path(scope, map, request, empty, sizes, result, outcome);
    REQUIRE(status == (sizes == path_requirements{} ? KHAOZ_OK : KHAOZ_ERROR_INSUFFICIENT_CAPACITY));
    add_sizes(rows, outcome, sizes);
}

product_outcome failure_of(const khaoz_tiles_product_outcome& record) {
    product_outcome outcome;
    outcome.kind = static_cast<khaoz_tiles_outcome_kind>(record.kind);
    outcome.parameter = static_cast<khaoz_tiles_outcome_parameter>(record.parameter);
    return outcome;
}

void export_sizes(const test::product_publication& version, const path_request& request, manifest_frame& rows) {
    const auto [status, required, result, outcome, refusal] =
        test::lent_scratch().find(version.lease.token, version.context, test::wire_search(request).request);
    REQUIRE(status == (test::all_zero(required) ? KHAOZ_OK : KHAOZ_ERROR_INSUFFICIENT_CAPACITY));
    REQUIRE(test::all_zero(refusal));
    add_sizes(rows, failure_of(outcome), {required.distances, required.parents, required.queue, required.goal_cells});
}

/// Searches through the exports and reads the walk back.
path_answer export_path(const test::product_publication& version, const path_request& request,
                        test::lent_scratch& scratch) {
    const test::wire_search search(request);
    const auto found = scratch.grow_and_find(version.lease.token, version.context, search.request);
    path_answer answer;
    answer.outcome = failure_of(found.outcome);
    if (answer.outcome.failed())
        return answer;
    const auto& path = found.result.path;
    answer.result.path.plane = path.plane;
    answer.result.path.start = {path.start.x, path.start.z};
    answer.result.path.endpoint = {path.endpoint.x, path.endpoint.z};
    answer.result.reached = found.result.reached != 0;
    answer.result.goal_index = found.result.goal_index;
    answer.result.expanded_cells = found.result.expanded_cells;
    answer.result.searches = found.result.searches;
    const auto read = scratch.read(found.result, path.length);
    REQUIRE(read.status == KHAOZ_OK);
    for (const auto& [x, z, plane] : read.steps)
        answer.steps.push_back({x, z, plane});
    return answer;
}

} // namespace

void replay_path(const tile_command& step, row_sink& sink) {
    constexpr std::array<std::string_view, 4> operations{"find-path", "find-path-to-any", "size-path",
                                                         "size-path-to-any"};
    row_reader input(step.input.payload);
    const auto operation = input.word() - 1;
    REQUIRE(operation < operations.size());
    REQUIRE(inventory_member(step.entry, "operation").string() == operations.at(operation));
    const auto mode = operation % 2 == 1 ? path_mode::ordered : path_mode::single;
    const bool sized = operation >= 2;

    const auto planes = integer(input);
    std::vector<path_query> queries;
    for (auto count = input.word(); count != 0; --count)
        queries.push_back(read_query(input, mode));
    // Every version is searched after the last publication, so an earlier read has to survive the later ones.
    test::exported_map map;
    std::deque<test::product_publication> published;
    while (!input.remaining().empty()) {
        map.publish(read_patch(input, planes));
        published.emplace_back(map.token(), map.last());
    }

    // One scratch for the whole step, so a small window also runs in storage that a larger one left behind.
    path_scratch scratch;
    test::lent_scratch lent;
    manifest_frame evaluated, exported;
    for (const auto& version : published) {
        const auto view = map_view(*version.snapshot);
        for (auto& [request, goals] : queries) {
            request.goals = goals;
            if (sized) {
                size_path(step.scope, view, request, evaluated);
                export_sizes(version, request, exported);
                continue;
            }
            add_path(evaluated, scratch.search(step.scope, view, request), mode);
            add_path(exported, export_path(version, request, lent), mode);
        }
    }
    compare_frame(step.expected, exported.encode(step.input.step));
    sink.append(step, evaluated.encode(step.input.step));
}

} // namespace khaoz::worlddata::tiles::trace

namespace {

using tile_words = std::array<std::int32_t, 3>;

std::vector<tile_words> step_words(const std::vector<tile_coord>& steps) {
    std::vector<tile_words> values;
    values.reserve(steps.size());
    for (const auto& [x, z, plane] : steps)
        values.push_back({x, z, plane});
    return values;
}

path_request to_goal(tile_coord start, tile_coord goal, std::int32_t radius) {
    path_request request;
    request.start = start;
    request.goal = goal;
    request.radius = radius;
    return request;
}

path_request to_any(tile_coord start, std::span<const tile_coord> goals, std::int32_t radius) {
    path_request request;
    request.start = start;
    request.mode = path_mode::ordered;
    request.goals = goals;
    request.radius = radius;
    return request;
}

constexpr tile_coord start_tile{20, 20, 0}, goal_east{23, 20, 0}, goal_west{17, 20, 0};

/// Every value a failed or refused call has to leave alone.
auto held_state(const path_scratch& scratch) {
    return std::tuple(scratch.distances, scratch.parents, scratch.queue, scratch.goal_cells, scratch.workspace.active,
                      scratch.workspace.used);
}

} // namespace

TEST_SUITE("tiles_path") {
    TEST_CASE("WinningLevelUsesOriginalGoalIndex") {
        const FpScope scope;
        test::exported_map published;
        published.publish(one_region({0, 0}));
        const auto held = published.current();
        const auto map = map_view(*held.snapshot);
        path_scratch scratch;

        // Both lie three tiles away. The flood discovers the west one first.
        for (const auto& goals : {std::array{goal_east, goal_west}, std::array{goal_west, goal_east}}) {
            CAPTURE(goals.front().x);
            const auto tied = scratch.search(scope, map, to_any(start_tile, goals, 5));
            CHECK(tied.result.reached);
            CHECK(tied.result.goal_index == 0);
            CHECK(tied.result.path.endpoint == plane_tile{goals.front().x, goals.front().z});
            CHECK(tied.result.path.length == 3);

            const auto alone = scratch.search(scope, map, to_any(start_tile, std::span(goals).first(1), 5));
            CHECK(alone.result.goal_index == 0);
            CHECK((step_words(alone.steps) == step_words(tied.steps)));
            const auto single = scratch.search(scope, map, to_goal(start_tile, goals.front(), 5));
            CHECK(single.result.goal_index == 0);
            CHECK((step_words(single.steps) == step_words(tied.steps)));
            // The single search stops in the middle of the level that the list search finishes.
            CHECK(single.result.expanded_cells < alone.result.expanded_cells);
        }
    }

    TEST_CASE("PartialWalkComparesDistancesPastSixtyFourBits") {
        const FpScope scope;
        test::exported_map published;
        published.publish(one_region(region_of(lowest_tile, lowest_tile)));
        const auto held = published.current();
        path_scratch scratch;
        const auto nearest =
            scratch.search(scope, map_view(*held.snapshot),
                           to_goal({lowest_tile + 1, lowest_tile + 1, 0}, {highest_tile, lowest_tile + 150001, 0}, 1));
        CHECK_FALSE(nearest.result.reached);
        CHECK(nearest.result.goal_index == -1);
        CHECK(nearest.result.expanded_cells == 9);
        CHECK(nearest.result.path.endpoint == plane_tile{lowest_tile + 2, lowest_tile + 2});
        CHECK((step_words(nearest.steps) == std::vector<tile_words>{{lowest_tile + 2, lowest_tile + 2, 0}}));
    }

    TEST_CASE("RefusedSearchesReportEveryCountAndLeaveTheWorkspaceAlone") {
        const FpScope scope;
        test::exported_map published;
        published.publish(one_region({0, 0}));
        const auto held = published.current();
        const auto map = map_view(*held.snapshot);
        const std::array goals{goal_east, goal_west};
        const auto request = to_any(start_tile, goals, 5);
        constexpr path_requirements needed{121, 121, 121, 2};

        path_scratch scratch;
        const auto first = scratch.search(scope, map, request);
        REQUIRE(scratch.workspace.used == needed);
        const auto before = held_state(scratch);
        const auto refuse = [&](const path_request& tried, khaoz_status wanted, const path_requirements& counts) {
            path_requirements required{7, 7, 7, 7};
            auto result = first.result;
            product_outcome outcome;
            CHECK(find_path(scope, map, tried, scratch.workspace, required, result, outcome) == wanted);
            CHECK(required == counts);
            CHECK(result.path == path_record{});
            CHECK((held_state(scratch) == before));
            return outcome;
        };

        const std::vector<std::function<void(path_workspace&)>> shortened{
            [](path_workspace& lent) { lent.distances = lent.distances.first(120); },
            [](path_workspace& lent) { lent.parents = lent.parents.first(120); },
            [](path_workspace& lent) { lent.queue = lent.queue.first(120); },
            [](path_workspace& lent) { lent.goal_cells = lent.goal_cells.first(1); },
        };
        for (std::size_t i = 0; i < shortened.size(); ++i) {
            CAPTURE(i);
            shortened[i](scratch.workspace);
            CHECK_FALSE(refuse(request, KHAOZ_ERROR_INSUFFICIENT_CAPACITY, needed).failed());
            scratch.lend({});
        }
        auto widest = request;
        widest.radius = max_search_radius;
        constexpr std::uint32_t most_cells = 8193U * 8193U;
        CHECK_FALSE(
            refuse(widest, KHAOZ_ERROR_INSUFFICIENT_CAPACITY, {most_cells, most_cells, most_cells, 2}).failed());

        constexpr std::uint64_t most_goals = highest_tile;
        CHECK(path_sizes(1, most_goals) == path_requirements{9, 9, 9, 2147483647U});
        CHECK_FALSE(path_sizes(1, most_goals + 1).has_value());

        struct failure {
            std::string_view name;
            path_request request;
            khaoz_tiles_outcome_parameter parameter;
        };
        const auto sized = [&](path_request changed, std::int32_t size) {
            changed.agent_size = size;
            return changed;
        };
        const std::vector<failure> failures{
            {"radius 0", to_goal(start_tile, start_tile, 0), KHAOZ_TILES_PARAMETER_MAX_RADIUS},
            {"radius 4097", to_goal(start_tile, start_tile, max_search_radius + 1), KHAOZ_TILES_PARAMETER_MAX_RADIUS},
            {"radius before start", to_goal({lowest_tile, 0, 0}, start_tile, max_search_radius + 1),
             KHAOZ_TILES_PARAMETER_MAX_RADIUS},
            {"west edge", to_goal({lowest_tile + 4, 0, 0}, {lowest_tile + 4, 0, 0}, 5), KHAOZ_TILES_PARAMETER_START},
            {"south edge", to_any({0, lowest_tile + 4, 0}, {}, 5), KHAOZ_TILES_PARAMETER_START},
            {"far east edge", to_goal({highest_tile - 5, 0, 0}, start_tile, 5), KHAOZ_TILES_PARAMETER_START},
            {"far north edge", to_goal({0, highest_tile - 5, 0}, start_tile, 5), KHAOZ_TILES_PARAMETER_START},
            {"start before size", sized(to_goal({lowest_tile, 0, 0}, start_tile, 5), 0), KHAOZ_TILES_PARAMETER_START},
            {"size 0", sized(request, 0), KHAOZ_TILES_PARAMETER_AGENT_SIZE},
            // The outcome comes before the scratch, which is far too short for this radius.
            {"size before scratch", sized(widest, lowest_tile), KHAOZ_TILES_PARAMETER_AGENT_SIZE},
        };
        for (const auto& [name, tried, parameter] : failures) {
            CAPTURE(name);
            const auto outcome = refuse(tried, KHAOZ_OK, {});
            CHECK(outcome.kind == KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE);
            CHECK(outcome.parameter == parameter);
        }

        auto steps = first.steps;
        CHECK(read_path(scratch.workspace, first.result, steps) == KHAOZ_OK);
        CHECK((step_words(steps) == step_words(first.steps)));
    }

    TEST_CASE("SearchesWithoutAMovementTestAcceptAnySize") {
        const FpScope scope;
        test::exported_map published;
        published.publish(one_region({0, 0}));
        const auto held = published.current();
        const auto map = map_view(*held.snapshot);
        path_scratch scratch;
        std::uint64_t last = 0;
        const auto walk_free = [&](path_request request, bool reached, const path_requirements& used) {
            request.agent_size = 0;
            const auto answer = scratch.search(scope, map, request);
            CHECK_FALSE(answer.outcome.failed());
            CHECK(answer.result.reached == reached);
            CHECK(answer.result.expanded_cells == 0);
            CHECK(answer.steps.empty());
            CHECK(answer.result.path.endpoint == plane_tile{request.start.x, request.start.z});
            CHECK(answer.result.path.search != 0);
            CHECK(answer.result.path.search != last);
            last = answer.result.path.search;
            CHECK(scratch.workspace.used == used);
            return answer.result;
        };

        // The nearest and the farthest start that a window of radius 5 allows, on both axes.
        for (const auto edge : {lowest_tile + 5, highest_tile - 6}) {
            CAPTURE(edge);
            const tile_coord corner{edge, edge, 3};
            CHECK(walk_free(to_goal(corner, {edge, edge, 9}, 5), true, {}).searches == 0);
            CHECK(walk_free(to_any(corner, {}, 5), false, {}).goal_index == -1);
        }
        CHECK(scratch.distances.empty());

        const std::array goals{goal_east, start_tile, start_tile};
        const auto listed = walk_free(to_any(start_tile, goals, 5), true, {121, 121, 121, 3});
        CHECK(listed.searches == 1);
        CHECK(listed.goal_index == 1);

        // A smaller window resets only the elements it uses.
        constexpr std::uint8_t idle = 77;
        std::ranges::fill(scratch.distances, idle);
        std::ranges::fill(scratch.parents, idle);
        std::ranges::fill(scratch.queue, idle);
        std::ranges::fill(scratch.goal_cells, idle);
        walk_free(to_any(start_tile, std::span(goals).last(1), 1), true, {9, 9, 9, 1});
        const auto left_alone = [](const auto& elements, std::size_t used) {
            return std::ranges::all_of(std::span(elements).subspan(used), [](auto value) { return value == idle; });
        };
        CHECK((left_alone(scratch.distances, 9) && left_alone(scratch.parents, 9) && left_alone(scratch.queue, 9) &&
               left_alone(scratch.goal_cells, 1)));

        // A search without a window still replaces the last one.
        const auto written = std::tuple(scratch.distances, scratch.parents, scratch.queue, scratch.goal_cells);
        CHECK(walk_free(to_goal(start_tile, start_tile, 5), true, {}).goal_index == 0);
        CHECK((written == std::tuple(scratch.distances, scratch.parents, scratch.queue, scratch.goal_cells)));
        CHECK(read_path(scratch.workspace, listed, {}) == KHAOZ_ERROR_STALE_HANDLE);
    }

    TEST_CASE("ReadChecksTheWholeChainBeforeItWritesAStep") {
        const FpScope scope;
        test::exported_map published;
        published.publish(one_region({0, 0}));
        const auto held = published.current();
        const auto map = map_view(*held.snapshot);
        const std::array goals{goal_east};
        const auto request = to_any(start_tile, goals, 4);

        path_scratch scratch, other;
        const auto older = scratch.search(scope, map, request);
        const auto foreign = other.search(scope, map, request);
        const auto found = scratch.search(scope, map, request);
        REQUIRE(found.result.path.length == 3);
        const auto intact = scratch.workspace;
        const std::tuple arrays(scratch.distances, scratch.parents);
        constexpr std::size_t side = 9, start = 4 * side + 4, end = start + 3;

        const tile_coord untouched{-7, -7, -7};
        const auto read = [&](std::size_t room, const path_result& result, khaoz_status wanted) {
            std::vector<tile_coord> steps(room, untouched);
            CHECK(read_path(scratch.workspace, result, steps) == wanted);
            auto expected = std::vector<tile_words>(room, {-7, -7, -7});
            if (wanted == KHAOZ_OK)
                expected = {{21, 20, 0}, {22, 20, 0}, {23, 20, 0}, {-7, -7, -7}};
            CHECK((step_words(steps) == expected));
        };
        read(4, found.result, KHAOZ_OK);
        read(2, found.result, KHAOZ_ERROR_INSUFFICIENT_CAPACITY);

        read(4, older.result, KHAOZ_ERROR_STALE_HANDLE);
        read(4, foreign.result, KHAOZ_ERROR_STALE_HANDLE);
        read(4, {}, KHAOZ_ERROR_STALE_HANDLE);
        scratch.workspace.active.search = 0;
        read(4, {}, KHAOZ_ERROR_STALE_HANDLE);
        scratch.workspace = intact;

        struct damage {
            std::string_view name;
            std::function<void(path_record&)> change;
        };
        const std::vector<damage> records{
            {"plane", [](path_record& path) { path.plane = 1; }},
            {"start", [](path_record& path) { ++path.start.x; }},
            {"origin", [](path_record& path) { --path.origin.z; }},
            {"endpoint", [](path_record& path) { --path.endpoint.x; }},
            {"endpoint outside", [](path_record& path) { path.endpoint.x = 25; }},
            {"side", [](path_record& path) { path.side = 7; }},
            {"even side", [](path_record& path) { ++path.side; }},
            {"negative side", [](path_record& path) { path.side = -9; }},
            {"length", [](path_record& path) { path.length = 2; }},
            {"length of every cell", [](path_record& path) { path.length = 81; }},
        };
        for (const auto& [name, change] : records) {
            CAPTURE(name);
            auto result = found.result;
            change(result.path);
            read(100, result, KHAOZ_ERROR_INVALID_ARGUMENT);
            if (name == "plane")
                continue;
            // The same damage in both copies has to fail on the window or on the chain.
            change(scratch.workspace.active);
            read(100, result, KHAOZ_ERROR_INVALID_ARGUMENT);
            scratch.workspace = intact;
        }

        const std::vector<std::function<void(path_workspace&)>> extents{
            [](path_workspace& lent) { lent.used = {}; },
            [](path_workspace& lent) { --lent.used.distances; },
            [](path_workspace& lent) { --lent.used.parents; },
            [](path_workspace& lent) { ++lent.used.queue; },
            [](path_workspace& lent) { ++lent.used.goals; },
            [](path_workspace& lent) { lent.distances = lent.distances.first(80); },
            [](path_workspace& lent) { lent.parents = lent.parents.first(80); },
            [](path_workspace& lent) { lent.queue = lent.queue.first(80); },
            [](path_workspace& lent) { lent.goal_cells = {}; },
        };
        for (std::size_t i = 0; i < extents.size(); ++i) {
            CAPTURE(i);
            extents[i](scratch.workspace);
            read(4, found.result, KHAOZ_ERROR_INVALID_ARGUMENT);
            scratch.workspace = intact;
        }

        const std::vector<std::function<void()>> chains{
            [&] { scratch.parents.at(start + 1) = direction_count; },
            [&] { scratch.parents.at(start + 1) = 0xff; },
            // Two cells that name each other.
            [&] { scratch.parents.at(end - 1) = KHAOZ_TILES_DIRECTION_WEST; },
            // The last column, which cannot be entered from the east.
            [&] {
                scratch.distances.at(end + 1) = 2;
                scratch.parents.at(end) = scratch.parents.at(end + 1) = KHAOZ_TILES_DIRECTION_WEST;
            },
            // Another cell that claims to be the start.
            [&] {
                scratch.parents.at(start + 1) = KHAOZ_TILES_DIRECTION_NORTH;
                scratch.distances.at(start + 1 - side) = 0;
            },
            [&] { scratch.distances.at(end) = 4; },
            [&] { scratch.distances.at(start + 1) = 2; },
            [&] { scratch.distances.at(start) = 1; },
            [&] { scratch.distances.at(start) = -1; },
        };
        for (std::size_t i = 0; i < chains.size(); ++i) {
            CAPTURE(i);
            chains[i]();
            read(4, found.result, KHAOZ_ERROR_INVALID_ARGUMENT);
            std::ranges::copy(std::get<0>(arrays), scratch.distances.begin());
            std::ranges::copy(std::get<1>(arrays), scratch.parents.begin());
        }
        read(4, found.result, KHAOZ_OK);
    }

    TEST_CASE("SearchIdsEndAfterTheLastOne") {
        constexpr auto last = std::numeric_limits<std::uint64_t>::max();
        search_ids fresh, ending(last - 1);
        CHECK(fresh.take() == 1);
        CHECK(fresh.take() == 2);
        CHECK(ending.take() == last - 1);
        CHECK(ending.take() == last);
        CHECK(ending.take() == 0);
        CHECK(ending.take() == 0);
    }
}
