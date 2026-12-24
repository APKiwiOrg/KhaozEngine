#include "common/fp_scope.hpp"
#include "khaoz/khaoz_tiles.h"
#include "tiles_map_fixture.hpp"
#include "tiles_path_fixture.hpp"
#include "tiles_product_fixture.hpp"
#include "worlddata/tiles/collision_map.hpp"
#include "worlddata/tiles/movement.hpp"
#include "worlddata/tiles/pathfinder.hpp"
#include "worldstore_checks.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <functional>
#include <initializer_list>
#include <limits>
#include <ostream>
#include <span>
#include <string_view>
#include <utility>
#include <vector>

#include <doctest/doctest.h>

namespace {
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;
using test::all_zero;
using test::same_bytes;

using tile_words = std::array<std::int32_t, 3>;

constexpr tile_coord start_tile{20, 20, 0}, goal_tile{23, 20, 0};
constexpr tile_words untouched{-0x5a5a5a5b, -0x5a5a5a5b, -0x5a5a5a5b};
constexpr auto single_mode = static_cast<std::uint8_t>(KHAOZ_TILES_PATH_SINGLE),
               step_west = static_cast<std::uint8_t>(KHAOZ_TILES_DIRECTION_WEST);
/// The first and last cell of the walk between the two tiles, in the window of radius 4.
constexpr std::size_t start_cell = 4 * 9 + 4, goal_cell = start_cell + 3;

/// Region (0, 0) with blocked tiles and nothing else.
test::map_input blocked_at(std::initializer_list<plane_tile> tiles) {
    std::vector<test::raw_flag> flags;
    for (const auto& [x, z] : tiles)
        flags.push_back({static_cast<std::size_t>(z * region_edge + x), blocked_flags});
    return test::one_region({0, 0}, flags);
}

path_request walk_to(tile_coord goal, std::int32_t radius = 4) {
    path_request request;
    request.start = start_tile;
    request.goal = goal;
    request.radius = radius;
    return request;
}

path_request walk_to_any(std::span<const tile_coord> goals, std::int32_t radius = 4) {
    path_request request;
    request.start = start_tile;
    request.mode = path_mode::ordered;
    request.goals = goals;
    request.radius = radius;
    return request;
}

std::vector<tile_words> words_of(const std::vector<khaoz_tiles_tile_coord>& steps) {
    std::vector<tile_words> words;
    words.reserve(steps.size());
    for (const auto& [x, z, plane] : steps)
        words.push_back({x, z, plane});
    return words;
}

/// Reads into one step more than the walk has, which has to keep its canary.
void check_walk(const test::lent_scratch& scratch, const test::find_answer& found, std::vector<tile_words> steps) {
    const auto length = static_cast<std::uint32_t>(steps.size());
    CHECK(found.result.path.length == length);
    const auto read = scratch.read(found.result, length + 1);
    CHECK(read.status == KHAOZ_OK);
    CHECK(read.counts.steps_written == length);
    CHECK(read.counts.steps_required == length);
    CHECK(all_zero(read.refusal));
    steps.push_back(untouched);
    CHECK((words_of(read.steps) == steps));
}

void check_unread(const test::lent_scratch& scratch, const khaoz_tiles_path_result& result, khaoz_status status) {
    const auto read = scratch.read(result, 100);
    CHECK(read.status == status);
    CHECK((all_zero(read.counts) && all_zero(read.refusal)));
    CHECK((words_of(read.steps) == std::vector<tile_words>(100, untouched)));
}

/// One argument of an export, or one array that an argument names.
struct storage_span {
    enum class use : std::uint8_t { input, lent, record };

    std::string_view name;
    std::size_t bytes, alignment;
    use kind;
};

template <class T>
constexpr storage_span span_of(std::string_view name, storage_span::use kind, std::size_t count = 1) {
    return {name, count * sizeof(T), alignof(T), kind};
}

constexpr std::size_t slot_bytes = 256, absent = std::numeric_limits<std::size_t>::max();

using placement = std::vector<std::size_t>;

placement apart(std::size_t count) {
    placement places;
    for (std::size_t i = 0; i < count; ++i)
        places.push_back(i * slot_bytes);
    return places;
}

template <class T> T* place(test::arena& storage, std::size_t offset) {
    return offset == absent ? nullptr : storage.at<T>(offset);
}

/// Moves every span onto the last word of every other one, off its alignment and away. Each time the call has to
/// clear the records that share nothing and leave every other byte as it was.
template <class Fill, class Call>
void check_refused_storage(std::span<const storage_span> spans, const Fill& fill, const Call& call) {
    constexpr std::size_t word = 8;
    const auto refuse = [&](const placement& places, std::size_t moved, std::size_t onto) {
        test::arena storage(spans.size() * slot_bytes);
        for (std::size_t i = 0; i < spans.size(); ++i)
            if (i != moved)
                fill(storage, places, i);
        if (places.at(moved) != absent)
            fill(storage, places, moved);
        auto wanted = storage;
        for (std::size_t i = 0; i < spans.size(); ++i)
            if (i != moved && i != onto && spans[i].kind == storage_span::use::record)
                wanted.clear(places.at(i), spans[i].bytes);
        CHECK(call(storage, places) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK((storage.bytes() == wanted.bytes()));
    };
    for (std::size_t moved = 0; moved < spans.size(); ++moved) {
        CAPTURE(spans[moved].name);
        for (std::size_t onto = 0; onto < spans.size(); ++onto) {
            if (moved == onto ||
                (spans[moved].kind == storage_span::use::input && spans[onto].kind == storage_span::use::input))
                continue;
            CAPTURE(spans[onto].name);
            auto places = apart(spans.size());
            places.at(moved) = places.at(onto) + (spans[onto].bytes - 1) / word * word;
            refuse(places, moved, onto);
        }
        auto places = apart(spans.size());
        if (spans[moved].alignment > 1) {
            CAPTURE("off its alignment");
            ++places.at(moved);
            refuse(places, moved, moved);
        }
        CAPTURE("away");
        places.at(moved) = absent;
        refuse(places, moved, moved);
    }
}

/// The arguments of khaoz_tiles_find_path for a radius of 1 and two goals.
struct find_storage {
    enum : std::uint8_t {
        context,
        request,
        goals,
        workspace,
        distances,
        parents,
        queue,
        goal_cells,
        required,
        result,
        outcome,
        refusal
    };
    static constexpr std::uint32_t cells = 9, goal_count = 2;
    static constexpr std::array spans{
        span_of<khaoz_tiles_read_context>("context", storage_span::use::input),
        span_of<khaoz_tiles_path_request>("request", storage_span::use::input),
        span_of<khaoz_tiles_tile_coord>("goals", storage_span::use::input, goal_count),
        span_of<khaoz_tiles_path_workspace>("workspace", storage_span::use::lent),
        span_of<std::int32_t>("distances", storage_span::use::lent, cells),
        span_of<std::uint8_t>("parents", storage_span::use::lent, cells),
        span_of<std::int32_t>("queue", storage_span::use::lent, cells),
        span_of<std::int32_t>("goal cells", storage_span::use::lent, goal_count),
        span_of<khaoz_tiles_path_requirements>("requirements", storage_span::use::record),
        span_of<khaoz_tiles_path_result>("result", storage_span::use::record),
        span_of<khaoz_tiles_product_outcome>("outcome", storage_span::use::record),
        span_of<khaoz_tiles_refusal>("refusal", storage_span::use::record),
    };

    khaoz_worldstore_token lease;
    khaoz_tiles_read_context held;
    khaoz_tiles_path_request asked;
    std::array<khaoz_tiles_tile_coord, goal_count> listed;

    void fill(test::arena& storage, const placement& places, std::size_t span) const {
        if (span == context)
            storage.put(places.at(span), held);
        if (span == goals)
            storage.put(places.at(span), listed);
        if (span == request) {
            auto sent = asked;
            sent.goals = place<khaoz_tiles_tile_coord>(storage, places.at(goals));
            sent.goal_count = goal_count;
            storage.put(places.at(span), sent);
        }
        if (span == workspace) {
            auto lent = test::lent_scratch().workspace;
            lent.distances = place<std::int32_t>(storage, places.at(distances));
            lent.parents = place<std::uint8_t>(storage, places.at(parents));
            lent.queue = place<std::int32_t>(storage, places.at(queue));
            lent.goal_cells = place<std::int32_t>(storage, places.at(goal_cells));
            lent.distance_capacity = lent.parent_capacity = lent.queue_capacity = cells;
            lent.goal_cell_capacity = goal_count;
            storage.put(places.at(span), lent);
        }
    }

    [[nodiscard]] khaoz_status call(test::arena& storage, const placement& places) const {
        return khaoz_tiles_find_path(lease, place<khaoz_tiles_read_context>(storage, places.at(context)),
                                     place<khaoz_tiles_path_request>(storage, places.at(request)),
                                     place<khaoz_tiles_path_workspace>(storage, places.at(workspace)),
                                     place<khaoz_tiles_path_requirements>(storage, places.at(required)),
                                     place<khaoz_tiles_path_result>(storage, places.at(result)),
                                     place<khaoz_tiles_product_outcome>(storage, places.at(outcome)),
                                     place<khaoz_tiles_refusal>(storage, places.at(refusal)));
    }
};

/// The arguments of khaoz_tiles_read_path for a finished search of radius 1.
struct read_storage {
    // The steps come last, so a capacity that another span overwrote reaches no record.
    enum : std::uint8_t { workspace, result, buffers, distances, parents, queue, goal_cells, counts, refusal, steps };
    static constexpr std::uint32_t cells = 9, goal_count = 2, room = 2;
    static constexpr std::array spans{
        span_of<khaoz_tiles_path_workspace>("workspace", storage_span::use::input),
        span_of<khaoz_tiles_path_result>("result", storage_span::use::input),
        span_of<khaoz_tiles_path_buffers>("buffers", storage_span::use::input),
        span_of<std::int32_t>("distances", storage_span::use::lent, cells),
        span_of<std::uint8_t>("parents", storage_span::use::lent, cells),
        span_of<std::int32_t>("queue", storage_span::use::lent, cells),
        span_of<std::int32_t>("goal cells", storage_span::use::lent, goal_count),
        span_of<khaoz_tiles_path_counts>("counts", storage_span::use::record),
        span_of<khaoz_tiles_refusal>("refusal", storage_span::use::record),
        span_of<khaoz_tiles_tile_coord>("steps", storage_span::use::lent, room),
    };

    const test::lent_scratch& searched;
    khaoz_tiles_path_result found;

    void fill(test::arena& storage, const placement& places, std::size_t span) const {
        const auto offset = places.at(span);
        const auto put_all = [&](const auto& values) {
            for (std::size_t i = 0; i < values.size(); ++i)
                storage.put(offset + i * sizeof(values[i]), values[i]);
        };
        if (span == workspace) {
            auto lent = searched.workspace;
            lent.distances = place<std::int32_t>(storage, places.at(distances));
            lent.parents = place<std::uint8_t>(storage, places.at(parents));
            lent.queue = place<std::int32_t>(storage, places.at(queue));
            lent.goal_cells = place<std::int32_t>(storage, places.at(goal_cells));
            storage.put(offset, lent);
        }
        if (span == result)
            storage.put(offset, found);
        if (span == buffers)
            storage.put(offset,
                        khaoz_tiles_path_buffers{place<khaoz_tiles_tile_coord>(storage, places.at(steps)), room, 0});
        if (span == distances)
            put_all(searched.arrays.distances);
        if (span == parents)
            put_all(searched.arrays.parents);
        if (span == queue)
            put_all(searched.arrays.queue);
        if (span == goal_cells)
            put_all(searched.arrays.goal_cells);
    }

    [[nodiscard]] static khaoz_status call(test::arena& storage, const placement& places) {
        return khaoz_tiles_read_path(place<khaoz_tiles_path_workspace>(storage, places.at(workspace)),
                                     place<khaoz_tiles_path_result>(storage, places.at(result)),
                                     place<khaoz_tiles_path_buffers>(storage, places.at(buffers)),
                                     place<khaoz_tiles_path_counts>(storage, places.at(counts)),
                                     place<khaoz_tiles_refusal>(storage, places.at(refusal)));
    }
};

} // namespace

TEST_SUITE("tiles_path_wire") {
    TEST_CASE("ReusedWorkspaceRejectsTheOldPath") {
        test::exported_map north_way, south_way;
        north_way.publish(blocked_at({{22, 19}, {22, 20}}));
        south_way.publish(blocked_at({{22, 20}, {22, 21}}));
        const auto north = north_way.current(), south = south_way.current();
        const test::wire_search search(walk_to(goal_tile));
        const std::vector<tile_words> over{{21, 21, 0}, {22, 21, 0}, {23, 21, 0}, {23, 20, 0}},
            under{{21, 19, 0}, {22, 19, 0}, {23, 19, 0}, {23, 20, 0}};

        test::lent_scratch scratch, other;
        const auto older = scratch.grow_and_find(north.lease.token, north.context, search.request);
        check_walk(scratch, older, over);
        const auto newer = scratch.grow_and_find(north.lease.token, north.context, search.request);
        const auto foreign = other.grow_and_find(south.lease.token, south.context, search.request);

        // Only the id tells the three results apart.
        for (const auto& found : {older, foreign}) {
            CHECK(found.result.path.search != newer.result.path.search);
            auto renamed = found.result.path;
            renamed.search = newer.result.path.search;
            CHECK(same_bytes(renamed, newer.result.path));
        }
        check_unread(scratch, older.result, KHAOZ_ERROR_STALE_HANDLE);
        check_unread(scratch, foreign.result, KHAOZ_ERROR_STALE_HANDLE);
        check_unread(other, newer.result, KHAOZ_ERROR_STALE_HANDLE);
        check_unread(scratch, {}, KHAOZ_ERROR_STALE_HANDLE);
        check_unread(test::lent_scratch(), {}, KHAOZ_ERROR_STALE_HANDLE);
        check_walk(scratch, newer, over);
        check_walk(other, foreign, under);

        // A search that opens no window reads and writes no array, and still ends the last one.
        const auto written = scratch.arrays;
        const test::wire_search home(walk_to(start_tile)), nowhere(walk_to_any({}));
        auto last = newer;
        for (const auto* early : {&home, &nowhere}) {
            const auto arrived = scratch.find(north.lease.token, north.context, early->request);
            CHECK(arrived.status == KHAOZ_OK);
            CHECK(arrived.result.reached == (early == &home ? 1 : 0));
            CHECK((all_zero(arrived.required) && all_zero(arrived.outcome) && all_zero(arrived.refusal)));
            CHECK((scratch.arrays == written));
            check_unread(scratch, last.result, KHAOZ_ERROR_STALE_HANDLE);
            check_walk(scratch, arrived, {});
            last = arrived;
        }
        test::lent_scratch bare;
        const auto arrived = bare.find(north.lease.token, north.context, home.request);
        CHECK(arrived.status == KHAOZ_OK);
        CHECK(bare.read(arrived.result, 0).status == KHAOZ_OK);
    }

    TEST_CASE("DamageAtTheCurrentIdIsInvalid") {
        test::exported_map map;
        map.publish(blocked_at({}));
        const auto held = map.current();
        const std::array goals{goal_tile};
        test::lent_scratch scratch;
        const auto found =
            scratch.grow_and_find(held.lease.token, held.context, test::wire_search(walk_to_any(goals)).request);
        const std::vector<tile_words> direct{{21, 20, 0}, {22, 20, 0}, {23, 20, 0}};
        check_walk(scratch, found, direct);
        const auto intact = scratch.workspace;
        const auto arrays = scratch.arrays;

        const std::vector<std::function<void(khaoz_tiles_path_record&)>> fields{
            [](auto& path) { ++path.plane; },      [](auto& path) { ++path.start.x; },
            [](auto& path) { ++path.start.z; },    [](auto& path) { ++path.origin.x; },
            [](auto& path) { ++path.origin.z; },   [](auto& path) { --path.endpoint.x; },
            [](auto& path) { ++path.endpoint.z; }, [](auto& path) { path.side += 2; },
            [](auto& path) { --path.length; },     [](auto& path) { ++path.length; },
            [](auto& path) { path.reserved = 1; },
        };
        for (std::size_t i = 0; i < fields.size(); ++i) {
            CAPTURE(i);
            auto damaged = found.result;
            fields[i](damaged.path);
            check_unread(scratch, damaged, KHAOZ_ERROR_INVALID_ARGUMENT);
            fields[i](scratch.workspace.active);
            check_unread(scratch, found.result, KHAOZ_ERROR_INVALID_ARGUMENT);
            scratch.workspace = intact;
        }

        const std::vector<std::function<void(khaoz_tiles_path_workspace&)>> extents{
            [](auto& lent) { --lent.used.distances; },
            [](auto& lent) { --lent.used.parents; },
            [](auto& lent) { --lent.used.queue; },
            [](auto& lent) { ++lent.used.goal_cells; },
            [](auto& lent) { lent.used = {}; },
            [](auto& lent) { --lent.distance_capacity; },
            [](auto& lent) { --lent.parent_capacity; },
            [](auto& lent) { --lent.queue_capacity; },
            [](auto& lent) { --lent.goal_cell_capacity; },
        };
        for (std::size_t i = 0; i < extents.size(); ++i) {
            CAPTURE(i);
            extents[i](scratch.workspace);
            check_unread(scratch, found.result, KHAOZ_ERROR_INVALID_ARGUMENT);
            scratch.workspace = intact;
        }

        const std::vector<std::function<void(test::path_arrays&)>> chains{
            [](auto& lent) { lent.parents.at(start_cell + 1) = direction_count; },
            // Two cells that name each other.
            [](auto& lent) { lent.parents.at(goal_cell - 1) = step_west; },
            [](auto& lent) { lent.distances.at(goal_cell - 1) = 3; },
        };
        for (std::size_t i = 0; i < chains.size(); ++i) {
            CAPTURE(i);
            chains[i](scratch.arrays);
            scratch.lend_all();
            check_unread(scratch, found.result, KHAOZ_ERROR_INVALID_ARGUMENT);
            // A call that only sizes the walk has checked it too.
            CHECK(scratch.read(found.result, 0).status == KHAOZ_ERROR_INVALID_ARGUMENT);
            scratch.arrays = arrays;
        }
        scratch.lend_all();
        check_walk(scratch, found, direct);
    }

    TEST_CASE("ShortStorageReportsEveryCountAndKeepsTheEarlierPath") {
        test::exported_map map;
        map.publish(blocked_at({}));
        const auto held = map.current();
        const auto lease = held.lease.token;
        const std::array goals{goal_tile, start_tile, goal_tile};
        const test::wire_search near(walk_to_any(std::span(goals).first(1), 5));
        test::lent_scratch scratch;
        const auto found = scratch.grow_and_find(lease, held.context, near.request);
        const std::vector<tile_words> direct{{21, 20, 0}, {22, 20, 0}, {23, 20, 0}};
        const auto lent = scratch.workspace;
        const auto arrays = scratch.arrays;

        const auto check_short = [&](test::lent_scratch& tried, const test::wire_search& search, std::uint32_t cells) {
            const auto before = tried.workspace;
            const auto refused = tried.find(lease, held.context, search.request);
            CHECK(refused.status == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
            CHECK(same_bytes(refused.required, {cells, cells, cells, search.request.goal_count}));
            CHECK((all_zero(refused.result) && all_zero(refused.outcome) && all_zero(refused.refusal)));
            CHECK(same_bytes(tried.workspace, before));
        };
        const std::vector<std::function<void(khaoz_tiles_path_workspace&)>> shortened{
            [](auto& tried) { --tried.distance_capacity; },
            [](auto& tried) { --tried.parent_capacity; },
            [](auto& tried) { --tried.queue_capacity; },
            [](auto& tried) { --tried.goal_cell_capacity; },
        };
        for (std::size_t i = 0; i < shortened.size(); ++i) {
            CAPTURE(i);
            shortened[i](scratch.workspace);
            check_short(scratch, near, 121);
            CHECK((scratch.arrays == arrays));
            scratch.workspace = lent;
            check_walk(scratch, found, direct);
        }
        // The largest window is only ever sized here. Its list holds the start, which needs the scratch all the same.
        test::lent_scratch bare;
        check_short(bare, test::wire_search(walk_to_any(goals, max_search_radius)), 8193U * 8193U);

        for (const std::uint32_t room : {0U, 2U}) {
            CAPTURE(room);
            const auto read = scratch.read(found.result, room);
            CHECK(read.status == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
            CHECK(read.counts.steps_written == 0);
            CHECK(read.counts.steps_required == 3);
            CHECK(all_zero(read.refusal));
            CHECK((words_of(read.steps) == std::vector<tile_words>(room, untouched)));
        }
        check_walk(scratch, found, direct);
    }

    TEST_CASE("PathExportsKeepOutcomeRefusalAndTransportApart") {
        test::exported_map map, other;
        test::product_document world;
        map.publish(blocked_at({}));
        other.publish(blocked_at({}));
        auto own = map.current();
        const auto foreign = other.current();
        const auto tiles_read = world.publish(test::empty_world());
        const std::array goals{goal_tile};
        const std::vector<tile_words> direct{{21, 20, 0}, {22, 20, 0}, {23, 20, 0}};
        test::lent_scratch scratch;
        const test::wire_search good(walk_to_any(goals)), home(walk_to(start_tile));
        const auto found = scratch.grow_and_find(own.lease.token, own.context, good.request);
        const auto lent = scratch.workspace;
        const auto arrays = scratch.arrays;
        const auto ask = [&](khaoz_worldstore_token lease, const khaoz_tiles_read_context& context,
                             const khaoz_tiles_path_request& request, khaoz_status status) {
            const auto before = scratch.workspace;
            const auto answer = scratch.find(lease, context, request);
            CHECK(answer.status == status);
            CHECK((all_zero(answer.required) && all_zero(answer.result)));
            CHECK(same_bytes(scratch.workspace, before));
            CHECK((scratch.arrays == arrays));
            return answer;
        };
        const auto check_failed = [&](path_request search, khaoz_tiles_outcome_parameter parameter) {
            CAPTURE(parameter);
            const auto answer = ask(own.lease.token, own.context, test::wire_search(search).request, KHAOZ_OK);
            khaoz_tiles_product_outcome expected{};
            expected.kind = static_cast<std::uint8_t>(KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE);
            expected.parameter = static_cast<std::uint8_t>(parameter);
            CHECK(same_bytes(answer.outcome, expected));
            CHECK(all_zero(answer.refusal));
        };
        const auto check_transport = [&](khaoz_worldstore_token lease, const khaoz_tiles_read_context& context,
                                         const khaoz_tiles_path_request& request, khaoz_status status) {
            const auto answer = ask(lease, context, request, status);
            CHECK((all_zero(answer.outcome) && all_zero(answer.refusal)));
        };

        // A bad window is found before the goals, which lie at an address that nothing may read.
        auto unread = good.request;
        unread.goals = std::bit_cast<const khaoz_tiles_tile_coord*>(std::uintptr_t{1} << 62U);
        unread.goal_count = 1000;
        auto beyond = unread;
        unread.radius = 0;
        beyond.start.x = std::numeric_limits<std::int32_t>::max();
        for (const auto& [request, parameter] :
             {std::pair{unread, KHAOZ_TILES_PARAMETER_MAX_RADIUS}, std::pair{beyond, KHAOZ_TILES_PARAMETER_START}}) {
            CAPTURE(parameter);
            const auto answer = ask(own.lease.token, own.context, request, KHAOZ_OK);
            CHECK((answer.outcome.parameter == parameter && all_zero(answer.refusal)));
            check_walk(scratch, found, direct);
        }

        // Each of these fails before the storage counts, which is one element short.
        --scratch.workspace.distance_capacity;
        check_failed(walk_to_any(goals, 0), KHAOZ_TILES_PARAMETER_MAX_RADIUS);
        check_failed(walk_to_any({}, max_search_radius + 1), KHAOZ_TILES_PARAMETER_MAX_RADIUS);
        auto edge = walk_to_any(goals);
        edge.start.x = std::numeric_limits<std::int32_t>::max() - 4;
        check_failed(edge, KHAOZ_TILES_PARAMETER_START);
        auto shapeless = walk_to(goal_tile);
        shapeless.agent_size = 0;
        check_failed(shapeless, KHAOZ_TILES_PARAMETER_AGENT_SIZE);
        scratch.workspace = lent;

        // The context comes before the values of the request, also for a search that needs no window.
        auto unknown_mode = good.request;
        unknown_mode.mode = 2;
        const test::wire_search no_radius(walk_to(start_tile, 0));
        auto bound = own.context;
        bound.expected_binding = 1;
        const std::array<const khaoz_tiles_path_request*, 4> refused{&good.request, &home.request, &no_radius.request,
                                                                     &unknown_mode};
        for (const auto* request : refused) {
            CAPTURE(request->radius);
            const auto check_refused = [&](khaoz_worldstore_token lease, const khaoz_tiles_read_context& context,
                                           khaoz_tiles_admission_reason reason) {
                const auto answer = ask(lease, context, *request, KHAOZ_OK);
                CHECK(all_zero(answer.outcome));
                test::check_reason(answer.refusal, reason);
            };
            check_refused(tiles_read.lease.token, tiles_read.context, KHAOZ_TILES_WRONG_FAMILY);
            check_refused(own.lease.token, foreign.context, KHAOZ_TILES_WRONG_LINEAGE);
            check_refused(own.lease.token, bound, KHAOZ_TILES_WRONG_BINDING);
            check_transport(map.token(), own.context, *request, KHAOZ_ERROR_WRONG_KIND);
        }

        const std::vector<std::function<void(khaoz_tiles_path_request&)>> malformed{
            [](auto& request) { --request.byte_size; },
            // An unknown mode in a request that a single search would take.
            [](auto& request) {
                request.mode = 2;
                request.goals = nullptr;
                request.goal_count = 0;
            },
            [](auto& request) { request.reserved[0] = 1; },
            [](auto& request) { request.reserved[6] = 1; },
            // An ordered search with a single goal, and a single one with a list.
            [](auto& request) { request.goal.x = 1; },
            [](auto& request) { request.goal.z = 1; },
            [](auto& request) { request.goal.plane = 1; },
            [](auto& request) { request.mode = single_mode; },
            [](auto& request) {
                request.mode = single_mode;
                request.goal_count = 0;
            },
            // More goals than an index can name, at an address that nothing may read.
            [](auto& request) {
                request.goals = std::bit_cast<const khaoz_tiles_tile_coord*>(std::uintptr_t{1} << 62U);
                request.goal_count = 0x80000000U;
            },
        };
        for (std::size_t i = 0; i < malformed.size(); ++i) {
            CAPTURE(i);
            auto request = good.request;
            malformed[i](request);
            check_transport(own.lease.token, own.context, request, KHAOZ_ERROR_INVALID_ARGUMENT);
        }
        auto newer = good.request;
        ++newer.abi_version;
        check_transport(own.lease.token, own.context, newer, KHAOZ_ERROR_UNSUPPORTED);

        // Both exports settle the workspace descriptor and the reserved word of the output.
        --scratch.workspace.byte_size;
        check_transport(own.lease.token, own.context, good.request, KHAOZ_ERROR_INVALID_ARGUMENT);
        check_unread(scratch, found.result, KHAOZ_ERROR_INVALID_ARGUMENT);
        scratch.workspace = lent;
        ++scratch.workspace.abi_version;
        check_transport(own.lease.token, own.context, good.request, KHAOZ_ERROR_UNSUPPORTED);
        check_unread(scratch, found.result, KHAOZ_ERROR_UNSUPPORTED);
        scratch.workspace = lent;
        // The word is settled before the window, and a search that opens none settles it too.
        scratch.workspace.active.reserved = 1;
        for (const auto* request :
             std::array<const khaoz_tiles_path_request*, 3>{&good.request, &home.request, &unread})
            check_transport(own.lease.token, own.context, *request, KHAOZ_ERROR_INVALID_ARGUMENT);
        check_unread(scratch, found.result, KHAOZ_ERROR_INVALID_ARGUMENT);
        scratch.workspace.active.reserved = 0;
        check_walk(scratch, found, direct);
        const khaoz_tiles_path_buffers reserved{nullptr, 0, 1};
        khaoz_tiles_path_counts counts;
        khaoz_tiles_refusal refusal;
        test::dirty(counts, refusal);
        CHECK(khaoz_tiles_read_path(&scratch.workspace, &found.result, &reserved, &counts, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK((all_zero(counts) && all_zero(refusal)));

        const auto released = own.lease.token;
        REQUIRE(own.lease.release() == KHAOZ_OK);
        check_transport(released, own.context, good.request, KHAOZ_ERROR_STALE_HANDLE);
        // No refusal above ended the first search, and its path needs no lease.
        check_walk(scratch, found, direct);
    }

    TEST_CASE("PathExportsLeaveSharedStorageAloneAndClearTheRest") {
        test::exported_map map;
        map.publish(blocked_at({}));
        const auto held = map.current();
        const std::array goals{tile_coord{900, 900, 0}, tile_coord{21, 20, 0}};
        const test::wire_search search(walk_to_any(goals, 1));
        const find_storage finding{held.lease.token, held.context, search.request, {search.goals[0], search.goals[1]}};
        const auto fill_search = [&](test::arena& storage, const placement& places, std::size_t span) {
            finding.fill(storage, places, span);
        };
        const auto find_stored = [&](test::arena& storage, const placement& places) {
            return finding.call(storage, places);
        };
        check_refused_storage(find_storage::spans, fill_search, find_stored);

        using in = find_storage;
        test::arena storage(in::spans.size() * slot_bytes);
        const auto places = apart(in::spans.size());
        for (std::size_t i = 0; i < in::spans.size(); ++i)
            finding.fill(storage, places, i);
        auto wanted = storage;
        CHECK(finding.call(storage, places) == KHAOZ_OK);
        khaoz_tiles_path_record path{};
        std::memcpy(&path, storage.at<std::byte>(places.at(in::result)), sizeof(path));
        CHECK(path.search != 0);
        path = {path.search, 0, {20, 20}, {19, 19}, {21, 20}, 3, 1, 0};
        khaoz_tiles_path_workspace lent{};
        std::memcpy(&lent, storage.at<std::byte>(places.at(in::workspace)), sizeof(lent));
        lent.active = path;
        lent.used = {in::cells, in::cells, in::cells, in::goal_count};
        wanted.put(places.at(in::workspace), lent);
        wanted.put(places.at(in::distances), std::array<std::int32_t, in::cells>{1, 1, 1, 1, 0, 1, 1, 1, 1});
        wanted.put(places.at(in::parents), std::array<std::uint8_t, in::cells>{4, 2, 5, 0, 0, 1, 6, 3, 7});
        wanted.put(places.at(in::queue), std::array<std::int32_t, in::cells>{4, 3, 5, 1, 7, 0, 2, 6, 8});
        wanted.put(places.at(in::goal_cells), std::array<std::int32_t, in::goal_count>{-1, 5});
        wanted.put(places.at(in::required), lent.used);
        wanted.put(places.at(in::result), khaoz_tiles_path_result{path, 1, 1, 1, 1, {}});
        wanted.clear(places.at(in::outcome), in::spans.at(in::outcome).bytes);
        wanted.clear(places.at(in::refusal), in::spans.at(in::refusal).bytes);
        CHECK((storage.bytes() == wanted.bytes()));

        // Inputs may share storage with each other, so a list can lie inside its request.
        test::lent_scratch scratch;
        auto inside = search.request;
        inside.goals = &inside.start;
        inside.goal_count = 1;
        CHECK(scratch.grow_and_find(held.lease.token, held.context, inside).result.goal_index == 0);

        const auto found = scratch.grow_and_find(held.lease.token, held.context, search.request);
        const read_storage reading{scratch, found.result};
        const auto fill_read = [&](test::arena& target, const placement& at, std::size_t span) {
            reading.fill(target, at, span);
        };
        check_refused_storage(read_storage::spans, fill_read, read_storage::call);

        using out = read_storage;
        test::arena read(out::spans.size() * slot_bytes);
        for (std::size_t i = 0; i < out::spans.size(); ++i)
            reading.fill(read, places, i);
        auto after = read;
        CHECK(out::call(read, places) == KHAOZ_OK);
        after.put(places.at(out::steps), khaoz_tiles_tile_coord{21, 20, 0});
        after.put(places.at(out::counts), khaoz_tiles_path_counts{1, 1});
        after.clear(places.at(out::refusal), out::spans.at(out::refusal).bytes);
        CHECK((read.bytes() == after.bytes()));
    }
}
