#include "abi/tiles_product_io.hpp"
#include "doctest_shared_ptr.hpp"
#include "tiles_outcome_rows.hpp"
#include "tiles_patch_product_fixture.hpp"
#include "tiles_product_fixture.hpp"
#include "worlddata/store/document.hpp"
#include "worlddata/tiles/product_read.hpp"
#include "worldstore_checks.hpp"

#include <algorithm>
#include <array>
#include <functional>
#include <limits>
#include <optional>
#include <ostream>
#include <string_view>
#include <vector>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;
using test::all_zero;

constexpr region_coord origin{0, 0};

template <class T>
concept plain_layer = requires { typename tile_layer<T>; };
static_assert(plain_layer<std::uint8_t> && plain_layer<std::uint16_t>);
static_assert(!plain_layer<decltype(region_plane::heights)::value_type::value_type>);

struct gap {
    khaoz_tiles_admission_reason reason;
    std::string_view field;
    std::optional<region_coord> region;
    std::optional<std::int32_t> plane;
};

struct fault {
    std::function<void()> apply;
    gap expected;
};

void check_gap(const product_check& actual, const gap& expected) {
    CHECK(actual.reason == expected.reason);
    CHECK(actual.field == expected.field);
    CHECK(actual.region == expected.region);
    CHECK(actual.plane == expected.plane);
    CHECK(actual.value.admitted == 0);
    CHECK(actual.value.generation == 0);
}

void check_admitted(const test::product_publication& publication, product_need need) {
    const auto check = admit_product(*publication.snapshot, publication.context, need);
    CHECK_FALSE(check.reason);
    CHECK(check.value.admitted == 1);
    CHECK(check.value.generation == publication.snapshot->generation());
}

void drop(std::uint8_t& mask, unsigned bit) { mask = static_cast<std::uint8_t>(mask & ~bit); }

/// Reads and releases one owned refusal detail.
std::vector<std::uint8_t> take_detail(khaoz_worldstore_token token) {
    std::vector<std::uint8_t> bytes(64);
    std::uint32_t required = 0;
    REQUIRE(khaoz_tiles_read_refusal(token, bytes.data(), 64, &required) == KHAOZ_OK);
    REQUIRE(khaoz_tiles_release_refusal(token) == KHAOZ_OK);
    CHECK(khaoz_tiles_release_refusal(token) == KHAOZ_ERROR_STALE_HANDLE);
    bytes.resize(required);
    return bytes;
}

} // namespace

TEST_SUITE("tiles_product_read") {
    TEST_CASE("EveryGapWinsOverAllLaterOnes") {
        test::legacy_product_document world;
        const auto publication = world.publish(test::complete_world());
        for (const auto need : {product_need::world, product_need::catalog, product_need::clearance})
            check_admitted(publication, need);

        std::shared_ptr<document> writer;
        REQUIRE(acquire_document(world.token(), writer) == KHAOZ_OK);
        auto context = publication.context;
        const auto state = [&]() -> admission& {
            return writer->draft<admission_block>(tile_key(admission_kind), change_cause::edit).value;
        };
        const auto fields = [&](region_coord coord) -> coverage& {
            return state().regions.at(tile_key(region_kind, coord));
        };
        const auto body = [&](region_coord coord) -> region_block& {
            return writer->draft<region_block>(tile_key(region_kind, coord), change_cause::edit);
        };
        const auto order = [&]() -> std::vector<region_coord>& {
            return writer->draft<tile_block<std::vector<region_coord>>>(tile_key(order_kind), change_cause::edit).value;
        };
        const auto remove = [&](tile_kind kind, region_coord coord = {}) {
            writer->remove(tile_key(kind, coord), change_cause::edit);
        };
        constexpr region_coord west{-1, 0};

        // Each step adds an earlier gap and keeps every later one in place.
        const std::vector<fault> steps{
            {[&] { state().clearance = false; }, {KHAOZ_TILES_INCOMPLETE_SCOPE, "clearance", {}, {}}},
            {[&] { ++context.expected_binding; }, {KHAOZ_TILES_WRONG_BINDING, {}, {}, {}}},
            {[&] { remove(catalog_kind); }, {KHAOZ_TILES_CATALOG_UNAVAILABLE, {}, {}, {}}},
            {[&] { drop(fields(origin).planes.at(1), 32); }, {KHAOZ_TILES_UNCOVERED_FIELD, "settings", origin, 1}},
            {[&] { drop(body(origin).planes.at(1).coverage, 1); }, {KHAOZ_TILES_UNCOVERED_FIELD, "heights", origin, 1}},
            {[&] { drop(body(origin).planes.at(0).coverage, 8); },
             {KHAOZ_TILES_UNCOVERED_FIELD, "overlayShape", origin, 0}},
            {[&] { drop(fields(origin).planes.at(0), 4); }, {KHAOZ_TILES_UNCOVERED_FIELD, "overlay", origin, 0}},
            {[&] { body(origin).markers_covered = false; }, {KHAOZ_TILES_UNCOVERED_FIELD, "markers", origin, {}}},
            {[&] { fields(origin).objects = false; }, {KHAOZ_TILES_UNCOVERED_FIELD, "objects", origin, {}}},
            {[&] { remove(region_kind, origin); }, {KHAOZ_TILES_UNCOVERED_FIELD, "region", origin, {}}},
            {[&] { fields(west).planes.pop_back(); }, {KHAOZ_TILES_UNCOVERED_FIELD, "heights", west, 1}},
            {[&] { fields({-2, 9}).membership = KHAOZ_TILES_UNKNOWN; },
             {KHAOZ_TILES_INCOMPLETE_SCOPE, "membership", region_coord{-2, 9}, {}}},
            {[&] { order().pop_back(); }, {KHAOZ_TILES_INCOMPLETE_SCOPE, "order", {}, {}}},
            {[&] { order().push_back({5, 5}); }, {KHAOZ_TILES_INCOMPLETE_SCOPE, "order", {}, {}}},
            {[&] { remove(geometry_kind); }, {KHAOZ_TILES_INCOMPLETE_SCOPE, "geometry", {}, {}}},
            {[&] { state().header = false; }, {KHAOZ_TILES_INCOMPLETE_SCOPE, "header", {}, {}}},
            {[&] { state().all_residents = false; }, {KHAOZ_TILES_INCOMPLETE_SCOPE, "residents", {}, {}}},
            {[&] { ++context.expected_lineage; }, {KHAOZ_TILES_WRONG_LINEAGE, {}, {}, {}}},
            {[&] { state().family = family::map; }, {KHAOZ_TILES_WRONG_FAMILY, {}, {}, {}}},
        };
        state().regions[tile_key(region_kind, {-2, 9})].membership = KHAOZ_TILES_ABSENT;
        for (const auto& step : steps) {
            CAPTURE(step.expected.reason);
            CAPTURE(step.expected.field);
            step.apply();
            const auto snapshot = writer->publish();
            check_gap(admit_product(*snapshot, context, product_need::clearance), step.expected);
        }
    }

    TEST_CASE("AMissingLayerAtTheOriginKeepsItsZeroIdentifiers") {
        test::legacy_product_document world;
        auto input = test::complete_world();
        const auto complete = world.publish(input);
        std::shared_ptr<const version> owner;
        khaoz_tiles_refusal refusal{};
        refusal.reason = 77;
        REQUIRE(acquire_product(complete.lease.token, &complete.context, product_need::clearance, owner, refusal) ==
                KHAOZ_OK);
        CHECK(owner == complete.snapshot);
        CHECK(all_zero(refusal));

        const auto resident = std::ranges::find(input.residents, origin, &test::region_draft::coord);
        REQUIRE(resident != input.residents.end());
        drop(resident->planes.front().coverage, 2);
        const auto partial = world.publish(input);
        REQUIRE(acquire_product(partial.lease.token, &partial.context, product_need::world, owner, refusal) ==
                KHAOZ_OK);
        CHECK_FALSE(owner);
        CHECK(refusal.present == 1);
        CHECK(refusal.family == KHAOZ_TILES_FAMILY_ADMISSION);
        CHECK(refusal.has_reason == 1);
        CHECK(refusal.reason == KHAOZ_TILES_UNCOVERED_FIELD);
        constexpr std::uint64_t region_and_plane = KHAOZ_TILES_HAS_REGION | KHAOZ_TILES_HAS_PLANE;
        CHECK(refusal.scalar_presence == region_and_plane);
        CHECK(refusal.rx == 0);
        CHECK(refusal.rz == 0);
        CHECK(refusal.plane == 0);
        REQUIRE(refusal.detail != 0);
        const std::vector<std::uint8_t> underlay{1, 0, 0,   0,   2,   0,   11,  1,   8,   0,
                                                 0, 0, 'u', 'n', 'd', 'e', 'r', 'l', 'a', 'y'};
        CHECK(take_detail(refusal.detail) == underlay);

        // The global gap comes first and names no region, so it owns no detail.
        input.all_residents = input.header_covered = input.catalog_covered = false;
        const auto scoped = world.publish(input);
        REQUIRE(acquire_product(scoped.lease.token, &scoped.context, product_need::world, owner, refusal) == KHAOZ_OK);
        CHECK_FALSE(owner);
        CHECK(refusal.reason == KHAOZ_TILES_INCOMPLETE_SCOPE);
        CHECK(refusal.scalar_presence == 0);
        CHECK(refusal.detail == 0);
    }

    TEST_CASE("TransportErrorsLeaveNoOwnerAndNoRefusal") {
        test::product_document world;
        auto publication = world.publish(test::empty_world());
        auto owner = publication.snapshot;
        khaoz_tiles_refusal refusal{};
        refusal.present = 1;
        auto lease = publication.lease.token;
        auto context = publication.context;
        const auto* input = &context;
        auto expected = KHAOZ_ERROR_INVALID_ARGUMENT;
        SUBCASE("null context") { input = nullptr; }
        SUBCASE("context size") { --context.byte_size; }
        SUBCASE("context version") {
            --context.abi_version;
            expected = KHAOZ_ERROR_UNSUPPORTED;
        }
        SUBCASE("document token") {
            lease = world.token();
            expected = KHAOZ_ERROR_WRONG_KIND;
        }
        SUBCASE("released lease") {
            REQUIRE(publication.lease.release() == KHAOZ_OK);
            expected = KHAOZ_ERROR_STALE_HANDLE;
        }
        CHECK(acquire_product(lease, input, product_need::world, owner, refusal) == expected);
        CHECK_FALSE(owner);
        CHECK(all_zero(refusal));
    }

    TEST_CASE("EachPublicationIsAdmittedOnItsOwnCoverageAndSelection") {
        auto world = std::make_unique<test::legacy_product_document>();
        auto input = test::complete_world();
        const auto first = world->publish(input);
        requirement identity{};
        identity.context = first.context;
        identity.operation = KHAOZ_TILES_WORLD_IDENTITY;
        CHECK(admit(*first.snapshot, identity).reason == KHAOZ_TILES_MISSING_CANONICAL);
        check_admitted(first, product_need::clearance);

        auto keyed = input;
        keyed.residents.resize(1);
        keyed.residents.front().planes.front().heights.emplace(4096, std::int16_t{70});
        keyed.all_residents = keyed.header_covered = keyed.catalog_covered = false;
        const auto scoped = world->publish(keyed);
        check_gap(admit_product(*scoped.snapshot, scoped.context, product_need::world),
                  {KHAOZ_TILES_INCOMPLETE_SCOPE, "residents", {}, {}});

        input.header_covered = false;
        input.same_catalog = true;
        const auto headless = world->publish(input);
        check_gap(admit_product(*headless.snapshot, headless.context, product_need::world),
                  {KHAOZ_TILES_INCOMPLETE_SCOPE, "header", {}, {}});

        input.header_covered = true;
        const auto restored = world->publish(input);
        CHECK(restored.context.expected_binding == first.context.expected_binding);
        check_admitted(restored, product_need::clearance);

        input.same_catalog = false;
        const auto reselected = world->publish(input);
        CHECK(reselected.context.expected_binding != first.context.expected_binding);
        check_admitted(reselected, product_need::catalog);
        check_gap(admit_product(*reselected.snapshot, first.context, product_need::catalog),
                  {KHAOZ_TILES_WRONG_BINDING, {}, {}, {}});
        CHECK_FALSE(admit_product(*reselected.snapshot, first.context, product_need::world).reason);

        input.catalog.reset();
        const auto deselected = world->publish(input);
        check_admitted(deselected, product_need::world);
        CHECK(product_view_of(*deselected.snapshot, product_need::world).catalog == nullptr);
        check_gap(admit_product(*deselected.snapshot, deselected.context, product_need::catalog),
                  {KHAOZ_TILES_CATALOG_UNAVAILABLE, {}, {}, {}});

        test::legacy_product_document other;
        const auto foreign = other.publish(test::complete_world());
        check_gap(admit_product(*first.snapshot, foreign.context, product_need::world),
                  {KHAOZ_TILES_WRONG_LINEAGE, {}, {}, {}});
        world.reset();
        check_admitted(first, product_need::clearance);
        check_admitted(reselected, product_need::catalog);
    }

    TEST_CASE("OmittedClearanceSettingsRefuseAndClearedOnesAreAnEmptyPlan") {
        test::legacy_product_document world;
        auto input = test::complete_world();
        const auto declared = world.publish(input);
        const auto* settings = product_view_of(*declared.snapshot, product_need::clearance).clearance;
        REQUIRE(settings);
        CHECK(required_row(settings->rules).size() == 1);
        CHECK(product_view_of(*declared.snapshot, product_need::catalog).clearance == nullptr);

        input.header.clearance.reset();
        input.header.clearance_action = block_action::keep;
        const auto omitted = world.publish(input);
        check_admitted(omitted, product_need::catalog);
        check_gap(admit_product(*omitted.snapshot, omitted.context, product_need::clearance),
                  {KHAOZ_TILES_INCOMPLETE_SCOPE, "clearance", {}, {}});

        input.header.clearance_action = block_action::clear;
        const auto cleared = world.publish(input);
        check_admitted(cleared, product_need::clearance);
        CHECK(product_view_of(*cleared.snapshot, product_need::clearance).clearance == nullptr);
    }

    TEST_CASE("ViewsResolveResidencyOrderAndCatalogKeysAsTheManagedLookupsDo") {
        test::product_document world;
        const auto input = test::complete_world();
        const auto publication = world.publish(input);
        const auto view = product_view_of(*publication.snapshot, product_need::catalog);
        CHECK(std::ranges::equal(view.order, input.residents, {}, {}, &test::region_draft::coord));
        CHECK(view.geometry.plane_count == 2);
        CHECK(view.resident(origin) != nullptr);
        CHECK(view.membership(origin) == KHAOZ_TILES_RESIDENT);
        CHECK(view.resident({0, 1}) == nullptr);
        CHECK(view.membership({0, 1}) == KHAOZ_TILES_UNLOADED);
        CHECK(view.membership({5, 5}) == KHAOZ_TILES_ABSENT);

        REQUIRE(view.catalog);
        const auto* water = find_material(*view.catalog, 4);
        REQUIRE(water);
        CHECK(water->kind == material_kind::water);
        CHECK(find_material(*view.catalog, 5) == nullptr);
        CHECK(find_archetype(*view.catalog, std::string("oak")) != nullptr);
        CHECK(find_archetype(*view.catalog, std::string("Oak")) == nullptr);

        auto blank = test::world_catalog();
        blank.archetypes.front().key = std::string{};
        blank.archetype_index.emplace(std::u16string{}, 0);
        CHECK(find_archetype(blank, std::string{}) == nullptr);
        CHECK(find_archetype(blank, std::u16string{}) == nullptr);
        CHECK(find_archetype(blank, std::nullopt) == nullptr);
    }

    TEST_CASE("OnlyAReachedValueFailsAndItKeepsItsOriginalAddress") {
        test::product_document world;
        auto input = test::short_layer_world();
        const auto one_plane = world.publish_drafted(input);
        const auto view = product_view_of(*one_plane.snapshot, product_need::world);
        const auto* body = view.resident(origin);
        REQUIRE(body);
        product_outcome outcome;
        CHECK(stored_height(*body, 0, 0, outcome) == std::int16_t{1});
        CHECK_FALSE(stored_height(test::store_region(test::empty_region(origin, 2)), 1, 0, outcome));
        CHECK(tile_value(view, {63, 63, 0}, settings_layer, outcome) == 0);
        CHECK(tile_value(view, {63, 63, 0}, underlay_layer, outcome) == 0);
        CHECK(tile_value(view, {64, 0, 0}, underlay_layer, outcome) == 0);
        CHECK_FALSE(outcome.failed());

        const auto reached = [&](const product_view& from, tile_coord tile, const auto& layer) {
            product_outcome failure;
            CHECK(tile_value(from, tile, layer, failure) == 0);
            return failure;
        };
        const auto reached_height = [](const region_block& from, std::int32_t plane, std::int32_t index) {
            product_outcome failure;
            CHECK_FALSE(stored_height(from, plane, index, failure));
            return failure;
        };
        const product_outcome second_height{KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE,
                                            KHAOZ_TILES_PARAMETER_NONE,
                                            KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS,
                                            origin,
                                            0,
                                            1};
        CHECK(reached_height(*body, 0, 1) == second_height);
        const auto shape = reached(view, {0, 0, 0}, overlay_shape_layer);
        CHECK(shape == product_outcome{KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE, KHAOZ_TILES_PARAMETER_NONE,
                                       KHAOZ_TILES_OUTCOME_FIELD_OVERLAY_SHAPE, origin, 0, 0});
        const auto record = outcome_record(shape);
        CHECK(record.kind == KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE);
        CHECK(record.field == KHAOZ_TILES_OUTCOME_FIELD_OVERLAY_SHAPE);
        constexpr std::uint32_t every_identifier = std::uint32_t{KHAOZ_TILES_OUTCOME_HAS_KEY} |
                                                   std::uint32_t{KHAOZ_TILES_OUTCOME_HAS_PLANE} |
                                                   std::uint32_t{KHAOZ_TILES_OUTCOME_HAS_INDEX};
        CHECK(record.presence == every_identifier);
        CHECK(record.index == 0);
        CHECK(all_zero(outcome_record({})));

        // The document plane is checked before the region, so an absent region cannot hide it.
        const auto document_plane = [](std::int32_t plane) {
            return product_outcome{KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE,
                                   KHAOZ_TILES_PARAMETER_PLANE,
                                   KHAOZ_TILES_OUTCOME_FIELD_NONE,
                                   std::nullopt,
                                   plane,
                                   std::nullopt};
        };
        CHECK(reached(view, {64, 0, 1}, underlay_layer) == document_plane(1));
        CHECK(reached(view, {0, 0, -1}, underlay_layer) == document_plane(-1));

        input.header.plane_count = 2;
        const auto two_planes = world.publish_drafted(input);
        check_admitted(two_planes, product_need::world);
        const auto edited = product_view_of(*two_planes.snapshot, product_need::world);
        const product_outcome region_plane_one{KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE,
                                               KHAOZ_TILES_PARAMETER_P,
                                               KHAOZ_TILES_OUTCOME_FIELD_NONE,
                                               origin,
                                               1,
                                               std::nullopt};
        CHECK(reached(edited, {0, 0, 1}, underlay_layer) == region_plane_one);
        CHECK(reached_height(*body, 1, 0) == region_plane_one);
        CHECK(reached(view, {0, 0, 1}, underlay_layer) == document_plane(1));
        CHECK_FALSE(reached(edited, {64, 0, 1}, underlay_layer).failed());

        static_cast<void>(stored_height(*body, 0, 1, outcome));
        static_cast<void>(tile_value(view, {0, 0, 0}, overlay_shape_layer, outcome));
        CHECK(outcome == second_height);
    }

    TEST_CASE("AnObjectIndexFailsOnlyWhenRead") {
        test::product_document world;
        auto input = test::empty_world();
        auto& draft = input.residents.emplace_back(test::empty_region(origin));
        draft.planes.front().heights.emplace(4096, std::int16_t{12});
        draft.objects.push_back(test::unresolved_object());
        const auto publication = world.publish(input);
        check_admitted(publication, product_need::world);
        const auto view = product_view_of(*publication.snapshot, product_need::world);
        const auto* body = view.resident(origin);
        REQUIRE(body);
        product_outcome outcome;
        CHECK(stored_height(*body, 0, 4095, outcome) == std::int16_t{12});
        CHECK_FALSE(outcome.failed());
        CHECK(object_at(*body, 1, outcome) == nullptr);
        CHECK(outcome.kind == KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE);
        CHECK(outcome.index == 1);
    }

    TEST_CASE("AFarEdgeOutsideTheCoordinateRangeNamesItsAxis") {
        constexpr std::int32_t last = std::numeric_limits<std::int32_t>::max() / 64;
        const auto rect = [](std::int32_t rx, std::int32_t rz) { return tile_rect{rx * 64, rz * 64, 64, 64}; };
        const auto failure = [](khaoz_tiles_outcome_field axis, region_coord region) {
            return product_outcome{KHAOZ_TILES_OUTCOME_INVALID_OPERATION,
                                   KHAOZ_TILES_PARAMETER_NONE,
                                   axis,
                                   region,
                                   std::nullopt,
                                   std::nullopt};
        };
        product_outcome outcome;
        CHECK(rect_x1(rect(last - 1, 0), region_coord{last - 1, 0}, outcome) == last * 64);
        CHECK(rect_z1(rect(0, last - 1), region_coord{0, last - 1}, outcome) == last * 64);
        CHECK_FALSE(outcome.failed());
        static_cast<void>(rect_x1(rect(last, 0), region_coord{last, 0}, outcome));
        CHECK(outcome == failure(KHAOZ_TILES_OUTCOME_FIELD_X_FAR_EDGE, {last, 0}));
        outcome = {};
        static_cast<void>(rect_z1(rect(0, last), region_coord{0, last}, outcome));
        CHECK(outcome == failure(KHAOZ_TILES_OUTCOME_FIELD_Z_FAR_EDGE, {0, last}));
    }

    TEST_CASE("OverlappingSpansStayUntouchedAndIndependentRecordsClear") {
        struct counts {
            std::uint32_t written, required;
        };
        constexpr std::uint8_t canary = 0xa5;
        alignas(8) std::array<std::uint8_t, 64> nested{};
        alignas(8) std::array<std::uint8_t, 64> payload{};
        nested.fill(canary);
        payload.fill(canary);
        khaoz_tiles_read_context context{};
        counts sizes{3, 4};
        khaoz_tiles_product_outcome outcome{};
        outcome.index = 5;
        khaoz_tiles_refusal refusal{};
        refusal.reason = 6;

        const output_range nested_input(nested.data(), 16);
        std::array inputs{output_range(&context), nested_input};
        std::array<std::uint8_t*, 3> targets{payload.data(), payload.data() + 16, payload.data() + 32};
        std::array<std::uint32_t, 3> slots{16, 16, 16};
        bool misaligned = false;
        void* shared_outcome = payload.data() + 24;
        void* shared_sizes = nested.data() + 8;
        auto* outcome_out = &outcome;
        auto* sizes_out = &sizes;
        auto* refusal_out = &refusal;
        bool valid = false, sizes_clear = true, outcome_clears = true, refusal_clears = true;
        SUBCASE("disjoint") { valid = true; }
        SUBCASE("inputs that share storage") {
            inputs[0] = nested_input;
            valid = true;
        }
        SUBCASE("empty null destination") {
            targets[2] = nullptr;
            slots[2] = 0;
            valid = true;
        }
        SUBCASE("second destination overlaps a nested input") { targets[1] = nested.data() + 15; }
        SUBCASE("third destination overlaps the first") { targets[2] = payload.data() + 15; }
        SUBCASE("null destination with a capacity") { targets[2] = nullptr; }
        SUBCASE("misaligned destination") { misaligned = true; }
        SUBCASE("null input") { inputs[0] = output_range(static_cast<const khaoz_tiles_read_context*>(nullptr)); }
        SUBCASE("record inside the second destination") {
            outcome_out = static_cast<khaoz_tiles_product_outcome*>(shared_outcome);
            outcome_clears = false;
        }
        SUBCASE("record inside a nested input") {
            sizes_out = static_cast<counts*>(shared_sizes);
            sizes_clear = false;
        }
        SUBCASE("records that share storage") {
            void* storage = refusal_out;
            outcome_out = static_cast<khaoz_tiles_product_outcome*>(storage);
            outcome_clears = refusal_clears = false;
        }
        SUBCASE("null record") {
            sizes_out = nullptr;
            sizes_clear = false;
        }
        std::array destinations{output_range(targets[0], slots[0]), output_range(targets[1], slots[1]),
                                output_range(targets[2], slots[2])};
        if (misaligned) {
            const void* odd = payload.data() + 33;
            destinations[2] = output_range(static_cast<const std::uint32_t*>(odd), 1);
        }
        const bool accepted = clear_product_records(inputs, destinations, sizes_out, outcome_out, refusal_out);
        CHECK(accepted == valid);
        if (accepted) {
            const std::array<std::uint8_t, 16> rows{};
            std::array<std::uint32_t, 3> written{}, required{};
            CHECK(copy_product({{std::span(rows).first(slots[0]), targets[0], slots[0], {written[0], required[0]}},
                                {std::span(rows).first(slots[1]), targets[1], slots[1], {written[1], required[1]}},
                                {std::span(rows).first(slots[2]), targets[2], slots[2], {written[2], required[2]}}}) ==
                  KHAOZ_OK);
        }
        CHECK(std::ranges::count(nested, canary) == 64);
        CHECK(std::ranges::count(payload, canary) == (valid ? 64 - slots[0] - slots[1] - slots[2] : 64));
        CHECK(sizes.required == (sizes_clear ? 0 : 4));
        CHECK(outcome.index == (outcome_clears ? 0 : 5));
        CHECK(refusal.reason == (refusal_clears ? 0 : 6));
    }

    TEST_CASE("AShortArrayReportsEverySizeAndFillsNothing") {
        const std::vector<float> positions{1, 2, 3};
        const std::vector<std::int32_t> indices{4, 5};
        const std::vector<std::uint8_t> text{6, 7, 8, 9};
        std::array<float, 3> position_buffer{-1, -1, -1};
        std::array<std::int32_t, 2> index_buffer{-1, -1};
        std::array<std::uint8_t, 4> text_buffer{0xa5, 0xa5, 0xa5, 0xa5};
        const auto position_canary = position_buffer;
        const auto index_canary = index_buffer;
        const auto text_canary = text_buffer;
        std::array<std::uint32_t, 3> capacity{3, 2, 4}, written{9, 9, 9}, required{};
        auto expected = KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
        SUBCASE("first") { --capacity[0]; }
        SUBCASE("second") { --capacity[1]; }
        SUBCASE("third") { --capacity[2]; }
        SUBCASE("exact") { expected = KHAOZ_OK; }
        CHECK(copy_product({{positions, position_buffer.data(), capacity[0], {written[0], required[0]}},
                            {indices, index_buffer.data(), capacity[1], {written[1], required[1]}},
                            {text, text_buffer.data(), capacity[2], {written[2], required[2]}}}) == expected);
        CHECK(required == std::array<std::uint32_t, 3>{3, 2, 4});
        if (expected == KHAOZ_OK) {
            CHECK(written == required);
            CHECK(std::ranges::equal(position_buffer, positions));
            CHECK(std::ranges::equal(index_buffer, indices));
            CHECK(std::ranges::equal(text_buffer, text));
        } else {
            CHECK(written == std::array<std::uint32_t, 3>{});
            CHECK(position_buffer == position_canary);
            CHECK(index_buffer == index_canary);
            CHECK(text_buffer == text_canary);
        }
        std::uint32_t none = 1, needed = 1;
        CHECK(copy_product({{std::span<const float>{}, static_cast<float*>(nullptr), 0, {none, needed}}}) == KHAOZ_OK);
        CHECK(none == 0);
        CHECK(needed == 0);
    }

    TEST_CASE("ACountPast32BitsReportsNoSize") {
        constexpr std::uint64_t most = std::numeric_limits<std::uint32_t>::max();
        constexpr std::uint32_t largest = std::numeric_limits<std::uint32_t>::max();
        std::array<std::uint32_t, 2> written{}, required{};
        const auto size = [&](std::array<std::uint64_t, 2> counts, std::uint32_t room) {
            written = {9, 9};
            required = {};
            return size_product({product_size{counts[0], room, {written[0], required[0]}},
                                 product_size{counts[1], room, {written[1], required[1]}}});
        };
        CHECK(size({most, 3}, largest) == KHAOZ_OK);
        CHECK((required == std::array{largest, 3U} && written == std::array{0U, 0U}));
        CHECK(size({3, most}, 3) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK((required == std::array{3U, largest} && written == std::array{0U, 0U}));
        for (const auto counts : {std::array{most + 1, std::uint64_t{3}}, std::array{std::uint64_t{3}, most + 1}}) {
            CHECK(size(counts, largest) == KHAOZ_ERROR_UNSUPPORTED);
            CHECK((required == std::array{0U, 0U} && written == std::array{9U, 9U}));
        }
    }

    TEST_CASE("AProductReadEndsInARefusalAFailureOrADelivery") {
        test::product_document world;
        const auto publication = world.publish_drafted(test::short_layer_world());
        auto context = publication.context;
        std::array<std::int16_t, 2> heights{-7, -7};
        std::uint32_t written = 0, required = 0;
        khaoz_tiles_product_outcome outcome{};
        khaoz_tiles_refusal refusal{};
        const auto first_heights = [](std::int32_t count) {
            return [count](const std::shared_ptr<const version>& owner, product_outcome& failure) {
                std::vector<std::int16_t> values;
                values.reserve(static_cast<std::size_t>(count));
                for (std::int32_t x = 0; x < count; ++x)
                    values.push_back(stored_height(*find_region(*owner, origin), 0, x, failure).value_or(0));
                return values;
            };
        };
        const auto deliver = [&](const std::vector<std::int16_t>& values) {
            return copy_product({{values, heights.data(), 2, {written, required}}});
        };
        const auto run = [&](std::int32_t count) {
            return read_product({publication.lease.token, &context, product_need::world}, outcome, refusal,
                                first_heights(count), deliver);
        };
        SUBCASE("delivery") {
            CHECK(run(1) == KHAOZ_OK);
            CHECK(heights == std::array<std::int16_t, 2>{1, -7});
            CHECK(written == 1);
            CHECK(all_zero(outcome));
            CHECK(all_zero(refusal));
        }
        SUBCASE("failure") {
            CHECK(run(2) == KHAOZ_OK);
            CHECK(outcome.kind == KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE);
            CHECK(outcome.index == 1);
            CHECK(all_zero(refusal));
            CHECK(heights == std::array<std::int16_t, 2>{-7, -7});
            CHECK(required == 0);
        }
        SUBCASE("measured before it is built") {
            bool built = false;
            const auto run_measured = [&](std::int32_t count, std::uint32_t room) {
                built = false;
                const auto measure = [&](const std::shared_ptr<const version>& owner, product_outcome& failure) {
                    return first_heights(count)(owner, failure).size();
                };
                const auto fit = [&](std::size_t size) {
                    return size_product({product_size{size, room, {written, required}}});
                };
                const auto build = [&](const std::shared_ptr<const version>& owner, product_outcome& failure) {
                    built = true;
                    return first_heights(count)(owner, failure);
                };
                return read_measured_product({publication.lease.token, &context, product_need::world}, outcome, refusal,
                                             measure, fit, build, deliver);
            };
            CHECK(run_measured(1, 0) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
            CHECK((!built && required == 1 && written == 0 && all_zero(outcome)));
            CHECK(run_measured(1, 2) == KHAOZ_OK);
            CHECK((built && written == 1 && heights == std::array<std::int16_t, 2>{1, -7}));
            CHECK(run_measured(2, 2) == KHAOZ_OK);
            CHECK((!built && outcome.kind == KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE));
        }
        SUBCASE("refusal") {
            ++context.expected_lineage;
            CHECK(run(2) == KHAOZ_OK);
            CHECK(refusal.reason == KHAOZ_TILES_WRONG_LINEAGE);
            CHECK(all_zero(outcome));
            CHECK(heights == std::array<std::int16_t, 2>{-7, -7});
            CHECK(required == 0);
        }
        SUBCASE("admitted map owner") {
            std::shared_ptr<document> writer;
            REQUIRE(acquire_document(world.token(), writer) == KHAOZ_OK);
            writer->draft<admission_block>(tile_key(admission_kind), change_cause::edit).value.family = family::map;
            khaoz_tiles_publication_info info{};
            info.generation = writer->publish()->generation();
            const test::product_publication map(world.token(), info);
            CHECK(deliver_product(map.snapshot, outcome, first_heights(2), deliver) == KHAOZ_OK);
            CHECK(outcome.kind == KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE);
            CHECK(written == 0);
            outcome = {};
            CHECK(deliver_product(map.snapshot, outcome, first_heights(1), deliver) == KHAOZ_OK);
            CHECK(heights == std::array<std::int16_t, 2>{1, -7});
            CHECK(all_zero(outcome));
        }
    }

    TEST_CASE("AFailedQueryWritesItsKindAndManagedParameterName") {
        const auto frame = [](const product_outcome& outcome) {
            trace::manifest_frame rows;
            CHECK(trace::add_failure(rows, outcome) == outcome.failed());
            return rows.encode(7);
        };
        product_outcome outcome;
        CHECK(frame(outcome) == trace::unhex("0700000000000000"));
        fail_argument(outcome, KHAOZ_TILES_PARAMETER_MAX_RADIUS);
        CHECK(frame(outcome) == trace::unhex("0700000002000000"
                                             "8403000002010100000001"
                                             "850300000b01090000006d6178526164697573"));
        CHECK(frame({KHAOZ_TILES_OUTCOME_INVALID_OPERATION, KHAOZ_TILES_PARAMETER_NONE,
                     KHAOZ_TILES_OUTCOME_FIELD_X_FAR_EDGE, origin, std::nullopt, std::nullopt}) ==
              trace::unhex("0700000002000000"
                           "8403000002010100000004"
                           "850300000b0000000000"));

        constexpr std::array<std::string_view, 8> names{"plane", "p",         "agentSize", "d",
                                                        "n",     "maxRadius", "start",     "planeCount"};
        for (std::size_t i = 0; i < names.size(); ++i)
            CHECK(trace::parameter_name(static_cast<khaoz_tiles_outcome_parameter>(i + 1)) == names.at(i));
    }
}
