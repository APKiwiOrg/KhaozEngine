#include "worlddata/tiles/collision_bake.hpp"

#include "common/fp_scope.hpp"
#include "fp_test_environment.hpp"
#include "khaoz/khaoz_tiles.h"
#include "tiles_format_replay.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_map_fixture.hpp"
#include "tiles_outcome_rows.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_world_replay.hpp"
#include "worlddata/tiles/admission.hpp"
#include "worldstore_checks.hpp"

#include <algorithm>
#include <array>
#include <barrier>
#include <cstddef>
#include <cstdint>
#include <iterator>
#include <limits>
#include <optional>
#include <ostream>
#include <span>
#include <string>
#include <string_view>
#include <thread>
#include <utility>
#include <vector>

#include <doctest/doctest.h>

namespace khaoz::worlddata::tiles::trace {
namespace {

/// A key is one UTF-16 unit, 0 for empty text or -1 for null.
nullable_manifest_text read_key(row_reader& input) {
    const auto key = integer(input);
    if (key < 0)
        return std::nullopt;
    return key == 0 ? std::string{} : std::string(1, static_cast<char>(key));
}

/// A ground world, its counted archetypes, then the counted object slots of each region.
test::product_input read_bake_world(row_reader& input) {
    auto world = read_ground_world(input);
    auto& archetypes = world.catalog.emplace().archetypes;
    for (auto left = input.count(16); left > 0; --left) {
        auto& row = archetypes.emplace_back();
        row.id = read_key(input);
        row.key = required_row(row.id);
        row.source_name = std::string("bake");
        row.collision = static_cast<collision_kind>(integer(input));
        row.size_x = integer(input);
        row.size_z = integer(input);
    }
    for (auto& body : world.residents)
        for (auto left = input.count(4); left > 0; --left) {
            auto& slot = body.objects.emplace_back();
            if (input.word() == 0)
                continue;
            auto& object = slot.emplace();
            object.archetype_id = read_key(input);
            object.x = integer(input);
            object.z = integer(input);
            object.plane = integer(input);
            object.rotation = integer(input);
        }
    return world;
}

std::optional<std::uint32_t> length(std::size_t count) { return static_cast<std::uint32_t>(count); }

void bake_rows(const fp::FpScope& scope, const version& world, row_reader& input, manifest_frame& rows) {
    REQUIRE(input.word() == KHAOZ_TILES_COLLISION_FULL);
    product_outcome outcome;
    const auto baked = bake_collision(scope, world, outcome);
    if (add_failure(rows, outcome))
        return;
    rows.signed_word(1, baked.plane_count);
    rows.number(2, field_type::u32, length(baked.regions.size()));
    for (const auto& [region, flag_offset, flag_count] : baked.regions) {
        rows.signed_word(3, region.rx);
        rows.signed_word(4, region.rz);
        for (auto left = std::span(baked.flags).subspan(flag_offset, flag_count); !left.empty();) {
            const auto bits = left.front();
            const auto end = std::ranges::find_if(left, [bits](std::uint16_t next) { return next != bits; });
            const auto run = static_cast<std::size_t>(std::distance(left.begin(), end));
            rows.number(5, field_type::u32, length(run));
            rows.number(6, field_type::u16, std::optional(bits));
            left = left.subspan(run);
        }
    }
    rows.number(7, field_type::u32, length(baked.operations.size()));
    for (const auto& [region, action] : baked.operations) {
        rows.number(8, field_type::u8, std::optional(static_cast<std::uint8_t>(action)));
        rows.signed_word(9, region.rx);
        rows.signed_word(10, region.rz);
    }
}

} // namespace

void replay_bake(const tile_command& step, row_sink& sink) {
    row_reader input(step.input.payload);
    REQUIRE(input.word() == 5);
    REQUIRE(inventory_member(step.entry, "operation").string() == "bake-collision");
    replay_worlds(step, input, {ground_world_bytes + 4, read_bake_world, bake_rows}, sink);
}

} // namespace khaoz::worlddata::tiles::trace

namespace {
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;
using test::all_zero;

constexpr std::int32_t limit = std::numeric_limits<std::int32_t>::max(), last_key = limit / 64;
constexpr region_coord home{0, 0};

/// Soil at 25 cm on every tile of one plane, with settings that allow walking.
region_block soil(region_coord coord) {
    auto body = test::empty_region(coord);
    auto& ground = body.planes.front();
    ground.heights.emplace(plane_tiles, std::int16_t{25});
    ground.underlay.emplace(plane_tiles, std::uint16_t{9});
    ground.settings.emplace(plane_tiles, std::uint8_t{0});
    return body;
}

/// A two by one solid of the fixture catalog.
region_object oak(tile_coord anchor, std::int32_t rotation = 0) {
    region_object object;
    object.archetype_id = std::string("oak");
    object.x = anchor.x;
    object.z = anchor.z;
    object.plane = anchor.plane;
    object.rotation = rotation;
    return object;
}

region_block with_objects(region_block body, std::vector<std::optional<region_object>> objects) {
    body.objects = std::move(objects);
    return body;
}

test::product_input world_of(std::vector<region_block> residents, std::int32_t plane_count = 1) {
    auto input = test::empty_world(plane_count);
    input.residents = std::move(residents);
    input.catalog = test::world_catalog();
    return input;
}

khaoz_tiles_collision_request full_request() {
    khaoz_tiles_collision_request request{};
    request.byte_size = static_cast<std::uint32_t>(sizeof(request));
    request.abi_version = KHAOZ_NATIVE_ABI_VERSION;
    return request;
}

struct bake_answer {
    khaoz_status status;
    khaoz_worldstore_token result;
    khaoz_tiles_product_outcome outcome;
    khaoz_tiles_refusal refusal;
};

bake_answer bake(khaoz_worldstore_token lease, const khaoz_tiles_read_context& context,
                 const khaoz_tiles_collision_request& request = full_request()) {
    bake_answer answer;
    test::dirty(answer);
    answer.status = test::with_hostile_fp([&] {
        return khaoz_tiles_bake_collision(lease, &context, &request, &answer.result, &answer.outcome, &answer.refusal);
    });
    return answer;
}

khaoz_status release_result(khaoz_worldstore_token token) {
    return test::with_hostile_fp([&] { return khaoz_tiles_release_collision(token); });
}

/// Releases a baked result on scope exit unless the test released it.
class owned_result {
  public:
    explicit owned_result(const test::product_publication& world) {
        const auto answer = bake(world.lease.token, world.context);
        REQUIRE(answer.status == KHAOZ_OK);
        REQUIRE(answer.result != 0);
        CHECK((all_zero(answer.outcome) && all_zero(answer.refusal)));
        token = answer.result;
    }
    ~owned_result() {
        if (token != 0)
            khaoz_tiles_release_collision(token);
    }
    owned_result(const owned_result&) = delete;
    owned_result& operator=(const owned_result&) = delete;

    khaoz_status release() { return release_result(std::exchange(token, 0)); }

    khaoz_worldstore_token token{};
};

struct result_room {
    std::uint32_t regions, flags, operations;
};

struct result_copy {
    khaoz_status status;
    std::vector<khaoz_tiles_collision_region> regions;
    std::vector<std::uint16_t> flags;
    std::vector<khaoz_tiles_collision_operation> operations;
    khaoz_tiles_collision_counts counts;
    khaoz_tiles_refusal refusal;

    [[nodiscard]] bool untouched() const {
        const auto dirty = [](const auto& rows) {
            return std::ranges::all_of(std::as_bytes(std::span(rows)),
                                       [](std::byte value) { return value == std::byte{test::canary}; });
        };
        return dirty(regions) && dirty(flags) && dirty(operations);
    }
};

result_copy empty_copy(result_room room) {
    result_copy copy;
    const auto dirty = [](auto& rows, std::uint32_t count) {
        rows.resize(count);
        for (auto& row : rows)
            test::dirty(row);
    };
    dirty(copy.regions, room.regions);
    dirty(copy.flags, room.flags);
    dirty(copy.operations, room.operations);
    test::dirty(copy.counts, copy.refusal);
    return copy;
}

khaoz_status fill(khaoz_worldstore_token token, result_copy& copy) {
    khaoz_tiles_collision_buffers buffers{};
    buffers.regions = copy.regions.data();
    buffers.flags = copy.flags.data();
    buffers.operations = copy.operations.data();
    buffers.region_capacity = static_cast<std::uint32_t>(copy.regions.size());
    buffers.flag_capacity = static_cast<std::uint32_t>(copy.flags.size());
    buffers.operation_capacity = static_cast<std::uint32_t>(copy.operations.size());
    return khaoz_tiles_read_collision(token, &buffers, &copy.counts, &copy.refusal);
}

result_copy read_result(khaoz_worldstore_token token, result_room room) {
    auto copy = empty_copy(room);
    copy.status = test::with_hostile_fp([&] { return fill(token, copy); });
    return copy;
}

constexpr auto plane_flags = static_cast<std::uint32_t>(plane_tiles);
constexpr result_room one_region{1, plane_flags, 1};

/// A result of the home region alone, which holds these flags on one plane.
void check_home(const result_copy& copy, const std::vector<std::uint16_t>& flags) {
    REQUIRE(copy.status == KHAOZ_OK);
    CHECK(copy.counts.plane_count == 1);
    CHECK((copy.counts.regions_written == 1 && copy.counts.regions_required == 1));
    CHECK((copy.counts.flags_written == plane_flags && copy.counts.flags_required == plane_flags));
    CHECK((copy.counts.operations_written == 1 && copy.counts.operations_required == 1));
    CHECK(all_zero(copy.refusal));
    const auto& region = copy.regions.front();
    CHECK((region.key.rx == home.rx && region.key.rz == home.rz));
    CHECK((region.flag_offset == 0 && region.flag_count == plane_flags));
    const auto& added = copy.operations.front();
    CHECK((added.key.rx == home.rx && added.key.rz == home.rz));
    CHECK((added.action == KHAOZ_TILES_UPSERT && all_zero(added.reserved)));
    CHECK((copy.flags == flags));
}

void check_height(const test::product_publication& world) {
    khaoz_tiles_height_request request{};
    request.byte_size = static_cast<std::uint32_t>(sizeof(request));
    request.abi_version = KHAOZ_NATIVE_ABI_VERSION;
    request.world_x = 0.5F;
    request.world_z = -0.5F;
    khaoz_tiles_height_result height{};
    khaoz_tiles_product_outcome outcome{};
    khaoz_tiles_refusal refusal{};
    CHECK(khaoz_tiles_sample_bilinear(world.lease.token, &world.context, &request, &height, &outcome, &refusal) ==
          KHAOZ_OK);
    CHECK((height.found == 1 && height.height_metres == 0.25F));
    CHECK((all_zero(outcome) && all_zero(refusal)));
}

product_outcome outcome_at(khaoz_tiles_outcome_kind kind, khaoz_tiles_outcome_field field, region_coord region) {
    product_outcome outcome;
    outcome.kind = kind;
    outcome.field = field;
    outcome.region = region;
    return outcome;
}

void check_outcome(const khaoz_tiles_product_outcome& record, const product_outcome& expected) {
    CHECK(record.kind == expected.kind);
    CHECK(record.parameter == expected.parameter);
    CHECK(record.field == expected.field);
    CHECK(record.reserved == 0);
    const auto bit = [](bool present, khaoz_tiles_outcome_presence flag) {
        return present ? static_cast<std::uint32_t>(flag) : 0U;
    };
    CHECK(record.presence == (bit(expected.region.has_value(), KHAOZ_TILES_OUTCOME_HAS_KEY) |
                              bit(expected.plane.has_value(), KHAOZ_TILES_OUTCOME_HAS_PLANE) |
                              bit(expected.index.has_value(), KHAOZ_TILES_OUTCOME_HAS_INDEX)));
    const auto region = expected.region.value_or(region_coord{});
    CHECK((record.rx == region.rx && record.rz == region.rz));
    CHECK((record.plane == expected.plane.value_or(0) && record.index == expected.index.value_or(0)));
}

/// A call whose arguments lie at offsets of one arena, and which records it still has to clear when it refuses.
template <std::size_t Records> struct placement {
    std::string_view name;
    std::array<std::size_t, Records> records;
    std::array<bool, Records> clears;
};

constexpr std::size_t absent = std::numeric_limits<std::size_t>::max();

template <class T> T* place(test::arena& storage, std::size_t offset) {
    return offset == absent ? nullptr : storage.at<T>(offset);
}

template <std::size_t Records>
test::arena cleared(const test::arena& storage, const placement<Records>& tried,
                    const std::array<std::size_t, Records>& sizes) {
    auto wanted = storage;
    for (std::size_t i = 0; i < Records; ++i)
        if (tried.clears.at(i))
            wanted.clear(tried.records.at(i), sizes.at(i));
    return wanted;
}

} // namespace

TEST_SUITE("tiles_bake") {
    TEST_CASE("FullBakeRetainsHiddenGroundAndDropsSpill") {
        constexpr std::size_t hidden = 3, blocked = 4, empty = 5, edge = 9 * 64 + 63;
        auto body = with_objects(soil(home), {oak({63, 9, 0})});
        auto& ground = body.planes.front();
        ground.underlay.emplace(plane_tiles, std::uint16_t{9}).at(empty) = 0;
        auto& settings = ground.settings.emplace(plane_tiles, std::uint8_t{0});
        settings.at(hidden) = tile_setting::NoDraw;
        settings.at(blocked) = tile_setting::Blocked;
        const auto expected = test::flat(1, {{blocked, 1}, {empty, 1}, {edge, 1}});

        std::optional<owned_result> held;
        {
            test::product_document document;
            const auto world = document.publish(world_of({body}));
            product_outcome outcome;
            const auto baked = bake_collision(khaoz::fp::FpScope{}, *world.snapshot, outcome);
            CHECK_FALSE(outcome.failed());
            CHECK((baked.flags == expected));
            CHECK((baked.regions.size() == 1 && baked.operations.size() == 1));
            held.emplace(world);
        }
        for (int repeat = 0; repeat < 2; ++repeat)
            check_home(read_result(held->token, one_region), expected);

        for (const auto room : {result_room{0, 0, 0}, result_room{0, plane_flags, 1},
                                result_room{1, plane_flags - 1, 1}, result_room{1, plane_flags, 0}}) {
            CAPTURE(room.regions);
            CAPTURE(room.flags);
            CAPTURE(room.operations);
            const auto copy = read_result(held->token, room);
            CHECK(copy.status == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
            CHECK(copy.counts.plane_count == 1);
            CHECK((copy.counts.regions_required == 1 && copy.counts.regions_written == 0));
            CHECK((copy.counts.flags_required == plane_flags && copy.counts.flags_written == 0));
            CHECK((copy.counts.operations_required == 1 && copy.counts.operations_written == 0));
            CHECK((copy.untouched() && all_zero(copy.refusal)));
        }
    }

    TEST_CASE("EachBakeStopsAtTheFirstManagedFailure") {
        constexpr region_coord west{-1, 0}, far_column{last_key, 0}, far_corner{last_key, last_key};
        const auto short_ground = [](region_coord coord) {
            auto body = soil(coord);
            body.planes.front().settings.emplace(7, std::uint8_t{0});
            return body;
        };
        const auto null_slot = [](region_coord coord, std::int32_t slot) {
            auto outcome = outcome_at(KHAOZ_TILES_OUTCOME_NULL_REFERENCE, KHAOZ_TILES_OUTCOME_FIELD_OBJECTS, coord);
            outcome.index = slot;
            return outcome;
        };
        const auto edge = [](khaoz_tiles_outcome_field axis, region_coord coord) {
            return outcome_at(KHAOZ_TILES_OUTCOME_INVALID_OPERATION, axis, coord);
        };
        product_outcome plane_count, missing_plane;
        fail_argument(plane_count, KHAOZ_TILES_PARAMETER_PLANE_COUNT);
        fail_argument(missing_plane, KHAOZ_TILES_PARAMETER_P, 1);
        missing_plane.region = home;
        auto short_settings =
            outcome_at(KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE, KHAOZ_TILES_OUTCOME_FIELD_SETTINGS, west);
        short_settings.plane = 0;
        short_settings.index = 7;

        struct failing_world {
            std::string_view name;
            test::product_input input;
            product_outcome expected;
        };
        const auto x_edge = KHAOZ_TILES_OUTCOME_FIELD_X_FAR_EDGE, z_edge = KHAOZ_TILES_OUTCOME_FIELD_Z_FAR_EDGE;
        const std::vector<failing_world> worlds{
            {"no plane", world_of({}, 0), plane_count},
            {"no plane before the last column", world_of({soil(far_column)}, 0), plane_count},
            {"last column", world_of({soil(home), soil(far_column)}), edge(x_edge, far_column)},
            {"last row before the last column", world_of({soil(home), soil(far_corner)}), edge(z_edge, far_corner)},
            {"plane the region lacks", world_of({soil(home)}, 2), missing_plane},
            {"ground of a later region before an object",
             world_of({with_objects(soil(home), {std::nullopt}), short_ground(west)}), short_settings},
            {"null slot", world_of({soil(home), with_objects(soil(west), {oak({-60, 4, 0}), std::nullopt})}),
             null_slot(west, 1)},
            {"footprint past the last column before a null slot",
             world_of({with_objects(soil(home), {oak({limit, 4, 0}), std::nullopt})}), edge(x_edge, home)},
            {"footprint past the last row", world_of({with_objects(soil(home), {oak({4, limit, 0}, 1)})}),
             edge(z_edge, home)},
        };
        for (const auto& [name, input, expected] : worlds) {
            CAPTURE(name);
            test::product_document document;
            const auto world = document.publish(input);
            product_outcome outcome;
            const auto baked = bake_collision(khaoz::fp::FpScope{}, *world.snapshot, outcome);
            CHECK((outcome == expected));
            CHECK((baked.plane_count == 0 && baked.regions.empty() && baked.flags.empty() && baked.operations.empty()));

            const auto answer = bake(world.lease.token, world.context);
            CHECK(answer.status == KHAOZ_OK);
            CHECK(answer.result == 0);
            check_outcome(answer.outcome, expected);
            CHECK(all_zero(answer.refusal));
            if (input.header.plane_count > 0)
                check_height(world);
        }

        for (const auto& input : {world_of({}), world_of({soil({last_key - 1, 0}), soil({0, last_key - 1})})}) {
            test::product_document document;
            const auto world = document.publish(input);
            const owned_result control(world);
            const auto regions = static_cast<std::uint32_t>(input.residents.size());
            const auto copy = read_result(control.token, {regions, regions * one_region.flags, regions});
            CHECK(copy.status == KHAOZ_OK);
            CHECK((copy.counts.plane_count == 1 && copy.counts.regions_written == regions));
            CHECK(std::ranges::all_of(copy.flags, [](std::uint16_t bits) { return bits == 0; }));
        }
    }

    TEST_CASE("BakeExportKeepsRequestRefusalAndTransportErrorsApart") {
        test::product_document document, other;
        test::exported_map map;
        const auto input = world_of({with_objects(soil(home), {std::nullopt})});
        auto world = document.publish(input);
        const auto foreign = other.publish(input);
        map.publish(test::two_plane_map());
        const auto flags = map.current();
        // The world fails at its null slot, so an answer without an outcome never reached the bake.
        const auto check_clear = [](const bake_answer& answer, khaoz_status status) {
            CHECK(answer.status == status);
            CHECK(answer.result == 0);
            CHECK(all_zero(answer.outcome));
        };
        CHECK(bake(world.lease.token, world.context).outcome.kind == KHAOZ_TILES_OUTCOME_NULL_REFERENCE);

        using request = khaoz_tiles_collision_request;
        const std::vector<void (*)(request&)> malformed{
            [](request& sent) { --sent.byte_size; },
            [](request& sent) { sent.mode = 2; },
            [](request& sent) { sent.prior_map = 1; },
            [](request& sent) { sent.prior_context.byte_size = 1; },
            [](request& sent) { sent.prior_context.abi_version = 1; },
            [](request& sent) { sent.prior_context.expected_lineage = 1; },
            [](request& sent) { sent.prior_context.expected_binding = 1; },
            [](request& sent) { sent.dirty.x = 1; },
            [](request& sent) { sent.dirty.z = 1; },
            [](request& sent) { sent.dirty.width = 1; },
            [](request& sent) { sent.dirty.height = 1; },
            [](request& sent) { sent.plane = 1; },
            [](request& sent) { sent.reserved[2] = 1; },
        };
        for (std::size_t i = 0; i < malformed.size(); ++i) {
            CAPTURE(i);
            auto sent = full_request();
            malformed[i](sent);
            const auto answer = bake(world.lease.token, world.context, sent);
            check_clear(answer, KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(all_zero(answer.refusal));
        }
        auto newer = full_request();
        ++newer.abi_version;
        check_clear(bake(world.lease.token, world.context, newer), KHAOZ_ERROR_UNSUPPORTED);
        auto incremental = full_request();
        incremental.mode = static_cast<std::uint8_t>(KHAOZ_TILES_COLLISION_INCREMENTAL);
        incremental.dirty = {1, 2, 3, 4};
        auto unread = world.context;
        --unread.byte_size;
        check_clear(bake(world.lease.token, unread), KHAOZ_ERROR_INVALID_ARGUMENT);
        check_clear(bake(0, unread, incremental), KHAOZ_ERROR_UNSUPPORTED);

        const auto refused = [&](const test::product_publication& lease, const khaoz_tiles_read_context& context,
                                 khaoz_tiles_admission_reason reason) {
            const auto answer = bake(lease.lease.token, context);
            check_clear(answer, KHAOZ_OK);
            test::check_reason(answer.refusal, reason);
        };
        refused(flags, flags.context, KHAOZ_TILES_WRONG_FAMILY);
        refused(world, foreign.context, KHAOZ_TILES_WRONG_LINEAGE);
        auto unbound = world.context;
        ++unbound.expected_binding;
        refused(world, unbound, KHAOZ_TILES_WRONG_BINDING);
        auto bare = input;
        bare.catalog.reset();
        const auto cleared_catalog = document.publish(bare);
        refused(cleared_catalog, cleared_catalog.context, KHAOZ_TILES_CATALOG_UNAVAILABLE);

        // One plane fewer would still fit, and would need eight gigabytes.
        const auto vast = document.publish(world_of({soil(home)}, 1048576));
        const auto oversized = bake(vast.lease.token, vast.context);
        check_clear(oversized, KHAOZ_ERROR_UNSUPPORTED);
        CHECK(all_zero(oversized.refusal));

        check_clear(bake(document.token(), world.context), KHAOZ_ERROR_WRONG_KIND);
        const auto released = world.lease.token;
        REQUIRE(world.lease.release() == KHAOZ_OK);
        check_clear(bake(released, world.context), KHAOZ_ERROR_STALE_HANDLE);
    }

    TEST_CASE("AResultIsItsOwnKindAndIsReleasedOnce") {
        test::product_document document;
        const auto world = document.publish(world_of({soil(home)}));
        const auto clear = test::flat(1);
        owned_result first(world), second(world);
        REQUIRE(first.token != second.token);
        const auto check_unread = [](khaoz_worldstore_token token, khaoz_status status) {
            const auto copy = read_result(token, one_region);
            CHECK(copy.status == status);
            CHECK((copy.untouched() && all_zero(copy.counts) && all_zero(copy.refusal)));
        };
        for (const auto token : {world.lease.token, document.token()}) {
            check_unread(token, KHAOZ_ERROR_WRONG_KIND);
            CHECK(release_result(token) == KHAOZ_ERROR_WRONG_KIND);
        }
        CHECK(khaoz_worldstore_release_lease(first.token) == KHAOZ_ERROR_WRONG_KIND);
        CHECK(khaoz_worldstore_destroy_document(first.token) == KHAOZ_ERROR_WRONG_KIND);
        CHECK(khaoz_tiles_release_refusal(first.token) == KHAOZ_ERROR_WRONG_KIND);
        CHECK(bake(first.token, world.context).status == KHAOZ_ERROR_WRONG_KIND);
        check_unread(0, KHAOZ_ERROR_STALE_HANDLE);
        CHECK(release_result(0) == KHAOZ_ERROR_STALE_HANDLE);
        check_home(read_result(first.token, one_region), clear);

        const auto token = first.token;
        auto raced = empty_copy(one_region);
        khaoz_status released = KHAOZ_ERROR_INTERNAL;
        {
            std::barrier start(2);
            const std::jthread reader([&] {
                start.arrive_and_wait();
                raced.status = fill(token, raced);
            });
            start.arrive_and_wait();
            released = first.release();
        }
        CHECK(released == KHAOZ_OK);
        if (raced.status == KHAOZ_OK) {
            check_home(raced, clear);
        } else {
            CHECK(raced.status == KHAOZ_ERROR_STALE_HANDLE);
            CHECK((raced.untouched() && all_zero(raced.counts)));
        }
        check_unread(token, KHAOZ_ERROR_STALE_HANDLE);
        CHECK(release_result(token) == KHAOZ_ERROR_STALE_HANDLE);
        check_home(read_result(second.token, one_region), clear);
    }

    TEST_CASE("BakeExportsLeaveSharedStorageAloneAndClearTheRest") {
        test::product_document document;
        const auto world = document.publish(world_of({soil(home)}));
        SUBCASE("bake") {
            constexpr std::size_t context = 0, request = 64, result = 128, outcome = 192, refusal = 256, bytes = 320;
            constexpr std::array sizes{sizeof(khaoz_worldstore_token), sizeof(khaoz_tiles_product_outcome),
                                       sizeof(khaoz_tiles_refusal)};
            const std::vector<placement<3>> refused{
                {"result in the context", {context + 16, outcome, refusal}, {false, true, true}},
                {"result in the request", {request + 56, outcome, refusal}, {false, true, true}},
                {"outcome in the context", {result, context + 20, refusal}, {true, false, true}},
                {"outcome in the request", {result, request + 8, refusal}, {true, false, true}},
                {"refusal in the context", {result, outcome, context + 16}, {true, true, false}},
                {"refusal in the request", {result, outcome, request + 8}, {true, true, false}},
                {"result in the outcome", {outcome + 16, outcome, refusal}, {false, false, true}},
                {"result in the refusal", {refusal + 40, outcome, refusal}, {false, true, false}},
                {"outcome in the refusal", {result, refusal + 44, refusal}, {true, false, false}},
                {"misaligned result", {result + 4, outcome, refusal}, {false, true, true}},
                {"misaligned outcome", {result, outcome + 2, refusal}, {true, false, true}},
                {"misaligned refusal", {result, outcome, refusal + 4}, {true, true, false}},
                {"no result", {absent, outcome, refusal}, {false, true, true}},
                {"no outcome", {result, absent, refusal}, {true, false, true}},
                {"no refusal", {result, outcome, absent}, {true, true, false}},
            };
            const auto check = [&](const placement<3>& tried, khaoz_status status) {
                CAPTURE(tried.name);
                test::arena storage(bytes + sizeof(khaoz_tiles_refusal));
                storage.put(context, world.context);
                storage.put(request, full_request());
                auto wanted = cleared(storage, tried, sizes);
                CHECK(khaoz_tiles_bake_collision(world.lease.token, storage.at<khaoz_tiles_read_context>(context),
                                                 storage.at<khaoz_tiles_collision_request>(request),
                                                 place<khaoz_worldstore_token>(storage, tried.records[0]),
                                                 place<khaoz_tiles_product_outcome>(storage, tried.records[1]),
                                                 place<khaoz_tiles_refusal>(storage, tried.records[2])) == status);
                if (status == KHAOZ_OK) {
                    const auto token = *storage.at<khaoz_worldstore_token>(result);
                    CHECK(release_result(token) == KHAOZ_OK);
                    wanted.put(result, token);
                }
                CHECK((storage.bytes() == wanted.bytes()));
            };
            check({"apart", {result, outcome, refusal}, {true, true, true}}, KHAOZ_OK);
            for (const auto& tried : refused)
                check(tried, KHAOZ_ERROR_INVALID_ARGUMENT);

            khaoz_worldstore_token token{};
            khaoz_tiles_product_outcome failure;
            khaoz_tiles_refusal denial;
            const auto sent = full_request();
            const auto without = [&](const khaoz_tiles_read_context* from, const khaoz_tiles_collision_request* asked) {
                test::dirty(token, failure, denial);
                CHECK(khaoz_tiles_bake_collision(world.lease.token, from, asked, &token, &failure, &denial) ==
                      KHAOZ_ERROR_INVALID_ARGUMENT);
                CHECK((token == 0 && all_zero(failure) && all_zero(denial)));
            };
            without(nullptr, &sent);
            without(&world.context, nullptr);
        }
        SUBCASE("read") {
            constexpr std::size_t counts = 0, refusal = 64, regions = 128, operations = 160, flags = 192,
                                  flags_end = flags + plane_tiles * sizeof(std::uint16_t), buffers = flags_end,
                                  bytes = buffers + 128;
            constexpr std::array sizes{sizeof(khaoz_tiles_collision_counts), sizeof(khaoz_tiles_refusal)};
            const owned_result baked(world);
            struct arrays {
                std::size_t regions, flags, operations;
                std::uint32_t reserved = 0;
            };
            const auto check = [&](const placement<2>& tried, const arrays& at, khaoz_status status) {
                CAPTURE(tried.name);
                CAPTURE(at.regions);
                CAPTURE(at.flags);
                CAPTURE(at.operations);
                test::arena storage(bytes);
                storage.put(buffers, khaoz_tiles_collision_buffers{
                                         place<khaoz_tiles_collision_region>(storage, at.regions),
                                         place<std::uint16_t>(storage, at.flags),
                                         place<khaoz_tiles_collision_operation>(storage, at.operations),
                                         one_region.regions, one_region.flags, one_region.operations, at.reserved});
                auto wanted = cleared(storage, tried, sizes);
                if (status == KHAOZ_OK) {
                    wanted.put(regions, khaoz_tiles_collision_region{{0, 0}, 0, plane_flags});
                    wanted.put(operations, khaoz_tiles_collision_operation{
                                               {0, 0}, static_cast<std::uint8_t>(KHAOZ_TILES_UPSERT), {}});
                    wanted.clear(flags, flags_end - flags);
                    wanted.put(counts, khaoz_tiles_collision_counts{1, 1, 1, plane_flags, plane_flags, 1, 1});
                }
                CHECK(khaoz_tiles_read_collision(baked.token, storage.at<khaoz_tiles_collision_buffers>(buffers),
                                                 place<khaoz_tiles_collision_counts>(storage, tried.records[0]),
                                                 place<khaoz_tiles_refusal>(storage, tried.records[1])) == status);
                CHECK((storage.bytes() == wanted.bytes()));
            };
            constexpr arrays apart{regions, flags, operations};
            const placement<2> usual{"apart", {counts, refusal}, {true, true}};
            check(usual, apart, KHAOZ_OK);
            const std::vector<placement<2>> refused{
                {"counts in the buffers", {buffers + 36, refusal}, {false, true}},
                {"counts in the regions", {regions + 12, refusal}, {false, true}},
                {"counts in the operations", {operations + 8, refusal}, {false, true}},
                {"counts in the flags", {flags_end - 28, refusal}, {false, true}},
                {"refusal in the buffers", {counts, buffers + 32}, {true, false}},
                {"refusal in the regions", {counts, regions + 8}, {true, false}},
                {"refusal in the operations", {counts, operations + 8}, {true, false}},
                {"refusal in the flags", {counts, flags_end - 48}, {true, false}},
                {"counts in the refusal", {refusal + 20, refusal}, {false, false}},
                {"misaligned counts", {counts + 2, refusal}, {false, true}},
                {"misaligned refusal", {counts, refusal + 4}, {true, false}},
                {"no counts", {absent, refusal}, {false, true}},
                {"no refusal", {counts, absent}, {true, false}},
            };
            for (const auto& tried : refused)
                check(tried, apart, KHAOZ_ERROR_INVALID_ARGUMENT);
            for (const auto& at : {arrays{buffers + 32, flags, operations}, arrays{regions, flags + 38, operations},
                                   arrays{regions, flags, buffers + 36}, arrays{flags_end - 16, flags, operations},
                                   arrays{regions, flags, regions + 12}, arrays{regions, flags, flags_end - 12},
                                   arrays{regions + 2, flags, operations}, arrays{regions, flags, operations + 2},
                                   arrays{absent, flags, operations}, arrays{regions, absent, operations},
                                   arrays{regions, flags, absent}, arrays{regions, flags, operations, 1}})
                check(usual, at, KHAOZ_ERROR_INVALID_ARGUMENT);

            khaoz_tiles_collision_counts written;
            khaoz_tiles_refusal denial;
            test::dirty(written, denial);
            CHECK(khaoz_tiles_read_collision(baked.token, nullptr, &written, &denial) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK((all_zero(written) && all_zero(denial)));
        }
    }

    TEST_CASE("RawTurnsReachTheFootprintUnmasked") {
        catalog_archetype archetype;
        archetype.size_x = 2;
        archetype.size_z = 5;
        const auto check = [&](std::int32_t rotation, tile_dimensions size) {
            CAPTURE(rotation);
            CHECK((rotated_dimensions(archetype, rotation) == size));
            CHECK((footprint(archetype, oak({-7, 9, 0}, rotation)) == tile_rect{-7, 9, size.x, size.z}));
        };
        for (const std::int32_t rotation : {0, 2, 6, -2, limit - 1, -limit - 1})
            check(rotation, {2, 5});
        for (const std::int32_t rotation : {1, 3, 7, -1, -3, limit, -limit})
            check(rotation, {5, 2});

        test::product_document document;
        const auto world = document.publish(world_of({with_objects(soil(home), {oak({3, 4, 0}, 7)})}));
        const auto* body = find_region(*world.snapshot, home);
        REQUIRE(body != nullptr);
        product_outcome outcome;
        const auto* object = object_at(*body, 0, outcome);
        REQUIRE(object != nullptr);
        CHECK(object->rotation == 7);
        const owned_result baked(world);
        check_home(read_result(baked.token, one_region), test::flat(1, {{4 * 64 + 3, 1}, {5 * 64 + 3, 1}}));
    }
}
