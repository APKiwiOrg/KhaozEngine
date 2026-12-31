#include "tiles_handover_replay.hpp"
#include "worlddata/tiles/collision_rebake.hpp"

#include "common/fp_scope.hpp"
#include "khaoz/khaoz_tiles.h"
#include "tiles_bake_fixture.hpp"
#include "tiles_format_replay.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_map_fixture.hpp"
#include "tiles_outcome_rows.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_world_replay.hpp"
#include "worldstore_checks.hpp"

#include <algorithm>
#include <barrier>
#include <cstddef>
#include <cstdint>
#include <deque>
#include <limits>
#include <memory>
#include <optional>
#include <ostream>
#include <string_view>
#include <thread>
#include <utility>
#include <vector>

#include <doctest/doctest.h>

namespace khaoz::test {
namespace {

/// One published flag map with its document, its lease and the content that it has to keep.
class prior_map {
  public:
    explicit prior_map(map_input map) : input_(std::move(map)), publication_(published(document_, input_)) {}

    [[nodiscard]] const product_publication& publication() const noexcept { return publication_; }
    khaoz_status release() { return publication_.lease.release(); }

    /// Publishes the map without its first region and leaves the lease as the last owner of this version.
    void supersede() {
        const auto first = input_.order.front();
        document_.publish({{{first, std::nullopt}}, {input_.order.begin() + 1, input_.order.end()}, input_.planes});
        publication_.snapshot.reset();
    }

    void check_unchanged() const {
        CHECK((copy_map(publication_.lease.token, publication_.context) == expected_copy(input_)));
        CHECK(head_generation(document_.token()) == publication_.snapshot->generation());
    }

  private:
    static product_publication published(exported_map& document, const map_input& input) {
        document.publish(input);
        return document.current();
    }

    map_input input_;
    exported_map document_;
    product_publication publication_;
};

} // namespace
} // namespace khaoz::test

namespace khaoz::worlddata::tiles::trace {
namespace {

/// A plane count, then the counted regions in map order with one layer of flags per plane.
test::map_input read_prior(row_reader& input) {
    test::map_input map{{}, {}, integer(input)};
    for (auto left = input.count(8); left > 0; --left) {
        const auto rx = integer(input), rz = integer(input);
        test::flag_list flags;
        for (std::int32_t plane = 0; plane < map.planes; ++plane) {
            const auto layer = required_row(read_ground_layer<std::uint16_t>(input));
            flags.insert(flags.end(), layer.begin(), layer.end());
        }
        map.rows.push_back({{rx, rz}, std::move(flags)});
        map.order.push_back({rx, rz});
    }
    return map;
}

void rebake_rows(const fp::FpScope& scope, const version& world, const std::deque<test::prior_map>& maps,
                 row_reader& input, manifest_frame& rows) {
    const auto prior = map_view(*maps.at(input.word()).publication().snapshot);
    const auto x = integer(input), z = integer(input), width = integer(input), height = integer(input);
    const auto plane = integer(input);
    const tile_rect dirty{x, z, width, height};
    REQUIRE(can_rebake(world, prior, dirty));
    product_outcome outcome;
    const auto baked = rebake_collision(scope, world, prior, dirty, plane, outcome);
    if (!add_failure(rows, outcome))
        add_result(rows, baked);
}

} // namespace

void replay_rebake(const tile_command& step, row_sink& sink) {
    row_reader input(step.input.payload);
    REQUIRE(input.word() == 6);
    REQUIRE(inventory_member(step.entry, "operation").string() == "rebake-collision");
    replay_handover_versions(
        step, input, ground_world_bytes + 4, read_bake_world,
        [&](const replay_versions& worlds, row_reader data) {
            std::deque<test::prior_map> maps;
            for (auto left = data.count(8); left > 0; --left)
                maps.emplace_back(read_prior(data));
            packed_answers rows(step);
            for (const auto& world : worlds)
                for (row_reader queries(data.remaining()); !queries.remaining().empty();)
                    rows.add([&](manifest_frame& answer) { rebake_rows(step.scope, *world, maps, queries, answer); });
            for (const auto& map : maps)
                map.check_unchanged();
            return rows.finish();
        },
        sink);
}

} // namespace khaoz::worlddata::tiles::trace

namespace {
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;
using test::all_zero;
using test::bake;
using test::bake_answer;
using test::flat;
using test::oak;
using test::oak_catalog;
using test::owned_result;
using test::prior_map;
using test::soil;
using test::with_objects;
using test::world_of;

constexpr std::int32_t limit = std::numeric_limits<std::int32_t>::max(),
                       least = std::numeric_limits<std::int32_t>::min();
constexpr region_coord home{0, 0}, west{-1, 0}, east{1, 0}, south{0, -1};

/// Clear flags on every region, which the map holds in the given order.
test::map_input clear_map(std::size_t planes, const std::vector<region_coord>& order) {
    test::map_input map{{}, order, static_cast<std::int32_t>(planes)};
    for (const auto region : order)
        map.rows.push_back({region, flat(planes)});
    return map;
}

khaoz_tiles_collision_request rebake_request(const prior_map& prior, const tile_rect& dirty, std::int32_t plane = 0) {
    auto request = test::full_request();
    request.mode = static_cast<std::uint8_t>(KHAOZ_TILES_COLLISION_INCREMENTAL);
    request.prior_map = prior.publication().lease.token;
    request.prior_context = prior.publication().context;
    request.dirty = {dirty.x, dirty.z, dirty.width, dirty.height};
    request.plane = plane;
    return request;
}

struct result_rows {
    test::map_copy map;
    std::vector<collision_operation> operations;

    bool operator==(const result_rows&) const = default;
};

result_rows copy_result(khaoz_worldstore_token token) {
    const auto required = test::read_result(token, {0, 0, 0}).counts;
    const auto copy =
        test::read_result(token, {required.regions_required, required.flags_required, required.operations_required});
    REQUIRE(copy.status == KHAOZ_OK);
    result_rows rows{{copy.counts.plane_count, {}, copy.flags}, {}};
    for (const auto& region : copy.regions)
        rows.map.keys.push_back({region.key.rx, region.key.rz});
    for (const auto& change : copy.operations)
        rows.operations.push_back({{change.key.rx, change.key.rz}, static_cast<khaoz_tiles_action>(change.action)});
    return rows;
}

/// No handle, no outcome and no refusal.
void check_status(const bake_answer& answer, khaoz_status status) {
    CHECK(answer.status == status);
    CHECK((answer.result == 0 && all_zero(answer.outcome) && all_zero(answer.refusal)));
}

} // namespace

TEST_SUITE("tiles_rebake") {
    TEST_CASE("RebakeTouchesOnlyTheRequestedPlaneOfExistingKeys") {
        constexpr std::size_t row = 10 * std::size_t{64}, second = plane_tiles;
        constexpr auto stride = static_cast<std::ptrdiff_t>(2 * plane_tiles);
        auto input = world_of({soil(home, 2), with_objects(soil(west, 2), {oak({-3, 10, 0})})}, 2);
        input.catalog = oak_catalog({4, 1});
        std::optional<owned_result> held, matched;
        result_rows full;
        {
            test::product_document document;
            const auto world = document.publish(input);
            const prior_map custom(
                {{{west, flat(2, {{row + 60, 0x4000}, {second + row + 63, 0x1000}})},
                  {home, flat(2, {{row, 0x0200}, {row + 1, 0x0100}, {row + 129, 0x2000}, {second + row + 1, 0x0800}})}},
                 {west, home},
                 2});
            held.emplace(world, rebake_request(custom, {1, 10, 1, 1}));
            custom.check_unchanged();

            const owned_result start(world);
            const auto baked = copy_result(start.token).map;
            test::map_input same{{}, baked.keys, 2};
            for (auto flags = baked.flags.begin(); const auto region : baked.keys) {
                same.rows.push_back({region, test::flag_list(flags, flags + stride)});
                flags += stride;
            }
            const prior_map exact(std::move(same));
            auto& settings = input.residents.front().planes.front().settings;
            settings.emplace(plane_tiles);
            test::set_tile(settings, row + 1, tile_setting::Blocked);
            const auto edited = document.publish(input);
            matched.emplace(edited, rebake_request(exact, {1, 10, 1, 1}));
            full = copy_result(owned_result(edited).token);
            CHECK((full.map != baked));
        }
        // Both documents and every lease are gone by now.
        const auto expected = test::expected_copy(
            {{{west,
               flat(2, {{row + 60, 0x4000}, {row + 61, 1}, {row + 62, 1}, {row + 63, 1}, {second + row + 63, 0x1000}})},
              {home, flat(2, {{row, 1}, {row + 129, 0x2000}, {second + row + 1, 0x0800}})}},
             {west, home},
             2});
        CHECK((copy_result(held->token) == result_rows{expected, {}}));
        CHECK((copy_result(matched->token) == result_rows{full.map, {}}));
    }

    TEST_CASE("EachRebakeStopsAtTheFirstManagedFailure") {
        constexpr std::int32_t last_key = limit / 64, last = last_key * 64;
        constexpr region_coord far_column{last_key, 0}, far_corner{last_key, last_key};
        const auto shortened = [](region_coord region) {
            auto body = soil(region, 2);
            body.planes.back().underlay.emplace(650, std::uint16_t{9});
            return body;
        };
        const auto widest = [](test::product_input world) {
            world.catalog = oak_catalog({2, limit});
            return world;
        };
        const auto argument = [](khaoz_tiles_outcome_parameter parameter, std::optional<std::int32_t> plane = {}) {
            product_outcome outcome;
            fail_argument(outcome, parameter, plane);
            return outcome;
        };
        const auto growth = [&](std::int32_t tiles) {
            auto outcome = argument(KHAOZ_TILES_PARAMETER_N);
            outcome.index = static_cast<std::uint32_t>(tiles);
            return outcome;
        };
        const auto edge = [](khaoz_tiles_outcome_field axis, region_coord region) {
            return test::outcome_at(KHAOZ_TILES_OUTCOME_INVALID_OPERATION, axis, region);
        };
        const auto slot = [](product_outcome outcome, region_coord region, std::uint32_t index) {
            outcome.region = region;
            outcome.index = index;
            outcome.field = KHAOZ_TILES_OUTCOME_FIELD_OBJECTS;
            return outcome;
        };
        auto lacks_plane = argument(KHAOZ_TILES_PARAMETER_P, 1);
        lacks_plane.region = east;
        auto short_ground =
            test::outcome_at(KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE, KHAOZ_TILES_OUTCOME_FIELD_UNDERLAY, home);
        short_ground.plane = 1;
        short_ground.index = 10 * 64 + 61;
        struct failing_rebake {
            std::string_view name;
            test::product_input world;
            std::vector<region_coord> stored;
            tile_rect dirty;
            std::int32_t plane;
            product_outcome expected;
        };
        const std::vector<failing_rebake> rebakes{
            {"first expansion before the plane", world_of({soil(home, 2)}, 2), {home}, {least, 5, 1, 1}, 2, growth(1)},
            {"new region in the last column before the plane",
             world_of({soil(far_column, 2)}, 2),
             {home},
             {last + 5, 5, 1, 1},
             2,
             edge(KHAOZ_TILES_OUTCOME_FIELD_X_FAR_EDGE, far_column)},
            {"last row before the last column",
             world_of({soil(far_corner, 2)}, 2),
             {home},
             {last + 5, last + 5, 1, 1},
             0,
             edge(KHAOZ_TILES_OUTCOME_FIELD_Z_FAR_EDGE, far_corner)},
            {"plane before its ground",
             world_of({shortened(home)}, 2),
             {home},
             {5, 20, 1, 1},
             2,
             argument(KHAOZ_TILES_PARAMETER_PLANE, 2)},
            {"first row of the next region",
             world_of({shortened(home), soil(east)}, 2),
             {home, east},
             {63, 9, 1, 1},
             1,
             lacks_plane},
            {"ground before the second expansion",
             widest(world_of({shortened(home)}, 2)),
             {home},
             {62, 10, 1, 1},
             1,
             short_ground},
            {"second expansion with full ground",
             widest(world_of({with_objects(soil(home, 2), {oak({5, 5, 0})})}, 2)),
             {home},
             {5, 5, 1, 1},
             0,
             growth(limit)},
            {"footprint on the requested plane",
             world_of({with_objects(soil(home, 2), {oak({limit, 5, 1}), oak({least, 5, 0})})}, 2),
             {home},
             {5, 5, 1, 1},
             0,
             slot(argument(KHAOZ_TILES_PARAMETER_N), home, 1)},
            {"the southern footprint is checked first",
             world_of({with_objects(soil(home, 2), {oak({least, 0, 0})}),
                       with_objects(soil(south, 2), {oak({least, -1, 0})})},
                      2),
             {home, south},
             {5, 0, 1, 1},
             0,
             slot(argument(KHAOZ_TILES_PARAMETER_N), south, 0)},
        };
        for (const auto& [name, input, stored, dirty, plane, expected] : rebakes) {
            CAPTURE(name);
            test::product_document document;
            const auto world = document.publish_drafted(input);
            const prior_map prior(clear_map(2, stored));
            product_outcome outcome;
            const auto baked = rebake_collision(khaoz::fp::FpScope{}, *world.snapshot,
                                                map_view(*prior.publication().snapshot), dirty, plane, outcome);
            CHECK((outcome == expected));
            CHECK((baked.plane_count == 0 && baked.regions.empty() && baked.flags.empty() && baked.operations.empty()));

            const auto answer = bake(world.lease.token, world.context, rebake_request(prior, dirty, plane));
            CHECK((answer.status == KHAOZ_OK && answer.result == 0 && all_zero(answer.refusal)));
            test::check_outcome(answer.outcome, expected);
            prior.check_unchanged();
        }
    }

    TEST_CASE("AVastSolidBlocksEveryStoredTileItCoversInBothBakes") {
        constexpr std::int32_t vast = 1'000'000'000, last_covered = vast / 64 - 1;
        const std::vector<region_coord> stored{
            home, {last_covered, last_covered}, {last_covered + 1, 0}, {0, last_covered + 1}, west};
        std::vector<test::region_draft> residents;
        residents.reserve(stored.size());
        for (const auto region : stored)
            residents.push_back(soil(region));
        residents.front().objects.emplace_back(oak({0, 0, 0}));
        auto input = world_of(std::move(residents));
        input.catalog = oak_catalog({vast, vast});
        auto flags = flat(stored.size());
        std::ranges::fill_n(flags.begin(), static_cast<std::ptrdiff_t>(2 * plane_tiles), blocked_flags);

        test::product_document document;
        const auto world = document.publish(input);
        const prior_map prior(clear_map(1, stored));
        const khaoz::fp::FpScope scope;
        product_outcome full_outcome, outcome;
        const auto full = bake_collision(scope, *world.snapshot, full_outcome);
        const auto rebaked =
            rebake_collision(scope, *world.snapshot, map_view(*prior.publication().snapshot), {0, 0, 1, 1}, 0, outcome);
        CHECK_FALSE((full_outcome.failed() || outcome.failed()));
        CHECK((full.flags == flags));
        CHECK((rebaked.flags == flags));
    }

    TEST_CASE("RebakeExportAdmitsTheWorldBeforeThePriorMap") {
        constexpr tile_rect dirty{5, 5, 1, 1};
        test::product_document document;
        const auto world = document.publish_drafted(world_of({soil(home)}));
        prior_map prior(clear_map(1, {home}));
        const auto request = rebake_request(prior, dirty);
        CHECK((copy_result(owned_result(world, request).token) == result_rows{{1, {home}, flat(1)}, {}}));

        // A malformed request never gets to the missing lease.
        auto malformed = request;
        malformed.reserved[2] = 1;
        check_status(bake(0, world.context, malformed), KHAOZ_ERROR_INVALID_ARGUMENT);
        malformed = request;
        --malformed.prior_context.byte_size;
        check_status(bake(0, world.context, malformed), KHAOZ_ERROR_INVALID_ARGUMENT);
        malformed = request;
        ++malformed.prior_context.abi_version;
        check_status(bake(0, world.context, malformed), KHAOZ_ERROR_UNSUPPORTED);

        const auto refused = [](const bake_answer& answer, khaoz_tiles_admission_reason reason) {
            CHECK((answer.status == KHAOZ_OK && answer.result == 0 && all_zero(answer.outcome)));
            test::check_reason(answer.refusal, reason);
        };
        auto unbound = request;
        ++unbound.prior_context.expected_binding;
        auto foreign = world.context;
        ++foreign.expected_lineage;
        auto missing = request;
        missing.prior_map = 0;
        refused(bake(world.lease.token, foreign, unbound), KHAOZ_TILES_WRONG_LINEAGE);
        refused(bake(world.lease.token, foreign, missing), KHAOZ_TILES_WRONG_LINEAGE);
        refused(bake(world.lease.token, world.context, unbound), KHAOZ_TILES_WRONG_BINDING);
        check_status(bake(0, world.context, unbound), KHAOZ_ERROR_STALE_HANDLE);
        check_status(bake(world.lease.token, world.context, missing), KHAOZ_ERROR_STALE_HANDLE);

        auto swapped = request;
        swapped.prior_map = world.lease.token;
        swapped.prior_context = world.context;
        refused(bake(world.lease.token, world.context, swapped), KHAOZ_TILES_WRONG_FAMILY);
        refused(bake(request.prior_map, request.prior_context, request), KHAOZ_TILES_WRONG_FAMILY);
        swapped.prior_map = document.token();
        check_status(bake(world.lease.token, world.context, swapped), KHAOZ_ERROR_WRONG_KIND);

        const prior_map deeper(clear_map(2, {home}));
        check_status(bake(world.lease.token, world.context, rebake_request(deeper, dirty)), KHAOZ_ERROR_UNSUPPORTED);
        const owned_result unread(world, rebake_request(deeper, {5, 5, 0, 1}, -1));
        CHECK((copy_result(unread.token) == result_rows{{2, {home}, flat(2)}, {}}));
        deeper.check_unchanged();

        // One plane fewer would still fit, and would need eight gigabytes.
        constexpr std::int32_t vast = 1048576;
        const auto tall = document.publish_drafted(world_of({soil(home)}, vast));
        const prior_map empty({{}, {}, vast});
        check_status(bake(tall.lease.token, tall.context, rebake_request(empty, dirty)), KHAOZ_ERROR_UNSUPPORTED);
        const owned_result beside(tall, rebake_request(empty, {200, 200, 1, 1}));
        CHECK((copy_result(beside.token) == result_rows{{vast, {}, {}}, {}}));

        prior.check_unchanged();
        REQUIRE(prior.release() == KHAOZ_OK);
        check_status(bake(world.lease.token, world.context, request), KHAOZ_ERROR_STALE_HANDLE);
    }

    TEST_CASE("ARebakeKeepsBothPublicationsThatItAdmitted") {
        test::product_document document;
        auto world = document.publish(world_of({soil(home), soil(south)}));
        prior_map prior(clear_map(1, {east, home}));
        const auto lease = world.lease.token;
        const auto request = rebake_request(prior, {63, 0, 1, 1});
        prior.supersede();
        CHECK(document.publish(world_of({soil(home)})).snapshot->generation() > world.snapshot->generation());
        world.snapshot.reset();
        bake_answer raced{};
        {
            std::barrier start(2);
            const std::jthread reader([&] {
                start.arrive_and_wait();
                raced.status = khaoz_tiles_bake_collision(lease, &world.context, &request, &raced.result,
                                                          &raced.outcome, &raced.refusal);
            });
            start.arrive_and_wait();
            CHECK(prior.release() == KHAOZ_OK);
            CHECK(world.lease.release() == KHAOZ_OK);
        }
        if (raced.status != KHAOZ_OK) {
            check_status(raced, KHAOZ_ERROR_STALE_HANDLE);
            return;
        }
        const result_rows expected{{1, {south, home}, flat(2)},
                                   {{east, KHAOZ_TILES_REMOVE}, {south, KHAOZ_TILES_UPSERT}}};
        CHECK((copy_result(raced.result) == expected));
        CHECK(test::release_result(raced.result) == KHAOZ_OK);
    }
}
