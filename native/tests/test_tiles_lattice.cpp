#include "worlddata/tiles/ground_lattice.hpp"

#include "common/fp_scope.hpp"
#include "fp_test_environment.hpp"
#include "tiles_format_replay.hpp"
#include "tiles_held_view.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_outcome_rows.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_world_replay.hpp"
#include "worldstore_checks.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <limits>
#include <optional>
#include <ostream>
#include <string>

#include <doctest/doctest.h>

namespace khaoz::worlddata::tiles::trace {
namespace {

region_coord key(row_reader& input) {
    const auto rx = integer(input), rz = integer(input);
    return {rx, rz};
}

region_plane read_plane(row_reader& input) {
    region_plane plane;
    if (const auto length = integer(input); length >= 0) {
        std::vector<std::int16_t> heights(static_cast<std::size_t>(length), static_cast<std::int16_t>(integer(input)));
        for (auto edits = input.count(8); edits > 0; --edits) {
            const auto index = input.word();
            heights.at(index) = static_cast<std::int16_t>(integer(input));
        }
        plane.heights.emplace(heights);
    }
    if (const auto length = integer(input); length >= 0)
        plane.overlay_shape.emplace(static_cast<std::size_t>(length), std::uint8_t{0});
    return plane;
}

test::product_input read_world(row_reader& input) {
    auto world = test::empty_world(integer(input));
    world.header.plane_height = single(input);
    world.header.tile_size = single(input);
    auto& unloaded = world.header.regions.emplace();
    for (auto left = input.count(8); left > 0; --left) {
        const auto coord = key(input);
        unloaded.emplace_back(manifest_region{coord.rx, coord.rz, std::string("AbC")});
    }
    for (auto left = input.count(12); left > 0; --left) {
        const auto coord = key(input);
        auto& body = world.residents.emplace_back(test::empty_region(coord, input.count(8)));
        for (auto& plane : body.planes)
            plane = read_plane(input);
    }
    return world;
}

void sample_rows(const corner_sample& sample, bool available, manifest_frame& rows) {
    const auto when = [](bool present, auto value) { return present ? std::optional(value) : std::nullopt; };
    const bool owned = sample.has_owner;
    rows.number(1, field_type::i16, when(available, sample.height_cm));
    rows.number(2, field_type::f32, when(available, sample.height_metres));
    rows.signed_word(3, when(owned, sample.owner.rx));
    rows.signed_word(4, when(owned, sample.owner.rz));
    rows.signed_word(5, when(owned, sample.source_plane));
    rows.number(6, field_type::i16, when(owned, sample.source_cm));
    rows.number(7, field_type::boolean, when(owned, static_cast<std::uint8_t>(sample.authored)));
}

void corner_rows(const fp::FpScope& scope, const version& world, row_reader& input, manifest_frame& rows) {
    const auto mode = static_cast<corner_mode>(input.word());
    const auto x = integer(input), z = integer(input), plane = integer(input);
    product_outcome outcome;
    const auto corner = read_corner(scope, world, {x, z, plane}, mode, outcome);
    if (add_failure(rows, outcome))
        return;
    if (mode == corner_mode::legacy)
        return sample_rows(corner.legacy, true, rows);
    const bool available = corner.availability == corner_availability::Available;
    sample_rows(corner.strict, available, rows);
    rows.number(8, field_type::u8, std::optional(static_cast<std::uint8_t>(corner.availability)));
    rows.number(9, field_type::u8, std::optional(corner.inspected_count));
    for (std::size_t i = 0; i < corner.inspected_count; ++i) {
        rows.signed_word(10, corner.inspected.at(i).rx);
        rows.signed_word(11, corner.inspected.at(i).rz);
    }
    rows.signed_word(12, available ? std::nullopt : std::optional(corner.blocking_owner.rx));
    rows.signed_word(13, available ? std::nullopt : std::optional(corner.blocking_owner.rz));
}

void height_rows(const fp::FpScope& scope, const version& world, row_reader& input, manifest_frame& rows) {
    const auto x = single(input), z = single(input);
    const auto plane = integer(input);
    product_outcome outcome;
    const auto height = sample_bilinear(scope, world, {x, z, plane}, outcome);
    if (!add_failure(rows, outcome))
        rows.number(1, field_type::f32, height.found ? std::optional(height.metres) : std::nullopt);
}

} // namespace

void replay_lattice(const tile_command& step, row_sink& sink) {
    row_reader input(step.input.payload);
    const auto operation = input.word();
    const bool corners = operation == 7;
    REQUIRE((corners || operation == 8));
    REQUIRE(inventory_member(step.entry, "operation").string() == (corners ? "read-corner" : "sample-bilinear"));

    replay_worlds(step, input, {20, read_world, corners ? corner_rows : height_rows}, sink);
}

} // namespace khaoz::worlddata::tiles::trace

namespace {
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;
using test::all_zero;

constexpr std::int32_t least = std::numeric_limits<std::int32_t>::min();
constexpr std::int32_t first_region = least / 64, last_region = std::numeric_limits<std::int32_t>::max() / 64;

test::region_draft flat_region(region_coord coord, std::int16_t height_cm) {
    auto body = test::empty_region(coord);
    body.planes.front().heights.emplace(4096, height_cm);
    return body;
}

khaoz_tiles_corner_result corner_at(const test::product_publication& world, khaoz_tiles_tile_coord tile,
                                    khaoz_tiles_corner_mode mode) {
    khaoz_tiles_corner_result result{};
    khaoz_tiles_product_outcome outcome{};
    khaoz_tiles_refusal refusal{};
    REQUIRE(khaoz_tiles_read_corner(world.lease.token, &world.context, tile, static_cast<std::uint8_t>(mode), &result,
                                    &outcome, &refusal) == KHAOZ_OK);
    REQUIRE(all_zero(outcome));
    REQUIRE(all_zero(refusal));
    return result;
}

void check_blocked(const khaoz_tiles_corner_result& corner, khaoz_tiles_corner_availability availability,
                   region_coord owner) {
    CHECK(corner.availability == availability);
    CHECK(corner.inspected_count == 1);
    CHECK(corner.inspected[0].rx == owner.rx);
    CHECK(corner.inspected[0].rz == owner.rz);
    CHECK(corner.inspected[1].rx == 0);
    CHECK(corner.blocking_owner.rx == owner.rx);
    CHECK(corner.blocking_owner.rz == owner.rz);
    CHECK(all_zero(corner.strict));
    CHECK(all_zero(corner.legacy));
}

/// Both exports behind one signature, with every argument placed in shared storage.
struct lattice_call {
    static constexpr std::size_t context = 0, request = 64, result = 128, outcome = 256, refusal = 384, bytes = 512;
    using storage = std::array<std::byte, bytes>;

    bool corner;
    std::uint8_t mode = KHAOZ_TILES_CORNER_STRICT;

    [[nodiscard]] std::size_t result_bytes() const {
        return corner ? sizeof(khaoz_tiles_corner_result) : sizeof(khaoz_tiles_height_result);
    }

    [[nodiscard]] khaoz_status run(khaoz_worldstore_token lease, storage& data,
                                   std::array<std::size_t, 3> outputs) const {
        const auto place = [&](std::size_t offset) -> void* { return data.data() + offset; };
        const auto* input = static_cast<const khaoz_tiles_read_context*>(place(context));
        auto* failure = static_cast<khaoz_tiles_product_outcome*>(place(outputs[1]));
        auto* denial = static_cast<khaoz_tiles_refusal*>(place(outputs[2]));
        if (corner)
            return khaoz_tiles_read_corner(lease, input, {0, 0, 0}, mode,
                                           static_cast<khaoz_tiles_corner_result*>(place(outputs[0])), failure, denial);
        return khaoz_tiles_sample_bilinear(lease, input, static_cast<const khaoz_tiles_height_request*>(place(request)),
                                           static_cast<khaoz_tiles_height_result*>(place(outputs[0])), failure, denial);
    }
};

} // namespace

TEST_SUITE("tiles_lattice") {
    TEST_CASE("CornerRowsCrossASeam") {
        test::product_document document;
        auto draft = test::empty_world(2);
        draft.header.plane_height = 3.0F;
        draft.residents = {flat_region({0, 0}, 100), flat_region({1, 0}, 200)};
        for (auto& region : draft.residents)
            region.planes.resize(2);
        std::array<std::int16_t, 4096> west_heights{};
        west_heights.fill(100);
        west_heights.back() = 115;
        draft.residents.front().planes.front().heights.emplace(west_heights);
        const auto world = document.publish_drafted(draft);
        const auto view = test::hold(world, world.context);
        khaoz_tiles_product_outcome outcome{};
        const std::array points{khaoz_tiles_height_point{64.5F, -10.0F}, khaoz_tiles_height_point{1.5F, -10.0F}};
        std::array<float, points.size()> answers{};
        for (std::size_t i = 0; i < points.size(); ++i) {
            REQUIRE(khaoz_tiles_query_lattice_height(view.get(), 1, points.at(i), &answers.at(i), &outcome) ==
                    KHAOZ_OK);
            REQUIRE(all_zero(outcome));
        }
        CHECK((answers == std::array{5.0F, 4.0F}));

        const khaoz_tiles_tile_rect rect{63, 62, 3, 3};
        std::array<std::int16_t, 9> corners{};
        REQUIRE(khaoz_tiles_query_corners(view.get(), 1, &rect, corners.data(), 9, &outcome) == KHAOZ_OK);
        REQUIRE(all_zero(outcome));
        CHECK((corners == std::array<std::int16_t, 9>{400, 500, 500, 415, 500, 500, 415, 500, 500}));
        const auto saved = corners;
        CHECK(khaoz_tiles_query_corners(view.get(), 1, &rect, corners.data(), 8, &outcome) ==
              KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(corners == saved);

        draft.residents.pop_back();
        const auto reduced = document.publish_drafted(draft);
        const auto smaller = test::hold(reduced, reduced.context);
        REQUIRE(khaoz_tiles_query_corners(smaller.get(), 1, &rect, corners.data(), 9, &outcome) == KHAOZ_OK);
        REQUIRE(all_zero(outcome));
        CHECK((corners == std::array<std::int16_t, 9>{400, 400, 300, 415, 415, 300, 415, 415, 300}));
    }

    TEST_CASE("PlaneLiftKeepsNegativeHeightsInANegativeRegion") {
        test::product_document document;
        auto input = test::empty_world(2);
        input.header.plane_height = -1.5F;
        input.residents = {flat_region({-1, -1}, -100)};
        input.residents.front().planes.resize(2);
        const auto world = document.publish_drafted(input);
        const auto view = test::hold(world, world.context);
        khaoz_tiles_product_outcome outcome{};
        float height{};
        REQUIRE(khaoz_tiles_query_lattice_height(view.get(), 1, {-63.5F, 63.5F}, &height, &outcome) == KHAOZ_OK);
        CHECK(height == -2.5F);
        CHECK(all_zero(outcome));
    }

    TEST_CASE("HeightsAroundTheOnlyRegionReadTheCornersThatItSupplies") {
        test::product_document document;
        auto draft = test::empty_world(2);
        draft.residents = {flat_region({0, 0}, 0)};
        draft.residents.front().planes.resize(2);
        std::array<std::int16_t, 4096> ground{};
        for (std::size_t i = 0; i < ground.size(); ++i)
            ground.at(i) = static_cast<std::int16_t>(i * 37 % 991 + 1);
        draft.residents.front().planes.front().heights.emplace(ground);
        const auto world = document.publish_drafted(draft);
        const auto view = test::hold(world, world.context);

        for (const std::int32_t west : {-3, -2, -1, 0, 62, 63, 64, 65, 66})
            for (const std::int32_t south : {-3, -2, -1, 0, 62, 63, 64, 65, 66})
                for (const std::int32_t plane : {0, 1}) {
                    CAPTURE(west);
                    CAPTURE(south);
                    CAPTURE(plane);
                    const auto metres = [&](std::int32_t x, std::int32_t z) {
                        return corner_at(world, {x, z, plane}, KHAOZ_TILES_CORNER_LEGACY).legacy.height_metres;
                    };
                    const float sw = metres(west, south), nw = metres(west, south + 1);
                    const float low = sw + (metres(west + 1, south) - sw) * 0.5F;
                    const float high = nw + (metres(west + 1, south + 1) - nw) * 0.5F;
                    const khaoz_tiles_height_point middle{static_cast<float>(west) + 0.5F,
                                                          -(static_cast<float>(south) + 0.5F)};
                    float answer = 0.F;
                    khaoz_tiles_product_outcome outcome{};
                    REQUIRE(khaoz_tiles_query_lattice_height(view.get(), plane, middle, &answer, &outcome) == KHAOZ_OK);
                    CHECK(answer == low + (high - low) * 0.5F);
                }
    }

    TEST_CASE("StrictOwnerStopsAtKnownUnloaded") {
        constexpr region_coord owner{2, 1}, west{1, 1};
        test::product_document document;
        auto input = test::empty_world();
        input.residents = {test::empty_region(owner), flat_region(west, 500), flat_region({last_region, 1}, 700)};
        const auto resident = document.publish(input);
        input.residents.erase(input.residents.begin());
        input.header.regions.emplace().emplace_back(manifest_region{owner.rx, owner.rz, std::string("AbC")});
        const auto unloaded = document.publish(input);

        const auto control = corner_at(resident, {128, 70, 0}, KHAOZ_TILES_CORNER_STRICT);
        CHECK(control.availability == KHAOZ_TILES_CORNER_AVAILABLE);
        CHECK(control.inspected_count == 1);
        CHECK(control.strict.has_owner == 1);
        CHECK(control.strict.owner.rx == owner.rx);
        CHECK(control.strict.height_cm == 0);
        CHECK(control.strict.authored == 0);
        CHECK(control.blocking_owner.rx == 0);
        CHECK(control.blocking_owner.rz == 0);

        const auto stepped = corner_at(resident, {192, 70, 0}, KHAOZ_TILES_CORNER_STRICT);
        CHECK(stepped.availability == KHAOZ_TILES_CORNER_AVAILABLE);
        CHECK(stepped.inspected_count == 2);
        CHECK(stepped.inspected[0].rx == owner.rx + 1);
        CHECK(stepped.inspected[1].rx == owner.rx);
        CHECK(stepped.strict.owner.rx == owner.rx);

        check_blocked(corner_at(unloaded, {128, 70, 0}, KHAOZ_TILES_CORNER_STRICT), KHAOZ_TILES_CORNER_KNOWN_UNLOADED,
                      owner);
        CHECK(corner_at(unloaded, {128, 70, 0}, KHAOZ_TILES_CORNER_LEGACY).legacy.height_cm == 500);

        check_blocked(corner_at(unloaded, {least, 70, 0}, KHAOZ_TILES_CORNER_STRICT), KHAOZ_TILES_CORNER_MISSING,
                      {first_region, 1});
        const auto wrapped = corner_at(unloaded, {least, 70, 0}, KHAOZ_TILES_CORNER_LEGACY);
        CHECK(wrapped.legacy.owner.rx == last_region);
        CHECK(wrapped.legacy.height_cm == 700);
        CHECK(wrapped.inspected_count == 0);
    }

    TEST_CASE("LatticeExportsLeaveSharedStorageAloneAndClearTheRest") {
        using call = lattice_call;
        test::product_document document;
        auto input = test::empty_world();
        input.residents = {flat_region({0, 0}, 25)};
        const auto world = document.publish(input);
        auto context = world.context;
        khaoz_tiles_height_request request{static_cast<std::uint32_t>(sizeof(request)), khaoz_native_abi_version(),
                                           0.5F, -0.5F, 0};
        struct attempt {
            std::array<std::size_t, 3> outputs{call::result, call::outcome, call::refusal};
            std::array<bool, 3> clears{true, true, true};
        };
        const auto check = [&](const call& target, const attempt& tried, khaoz_status expected) {
            CAPTURE(target.corner);
            CAPTURE(tried.outputs[0]);
            CAPTURE(tried.outputs[1]);
            CAPTURE(tried.outputs[2]);
            call::storage data;
            data.fill(std::byte{0xa5});
            std::memcpy(data.data() + call::context, &context, sizeof(context));
            std::memcpy(data.data() + call::request, &request, sizeof(request));
            auto wanted = data;
            const std::array<std::size_t, 3> sizes{target.result_bytes(), sizeof(khaoz_tiles_product_outcome),
                                                   sizeof(khaoz_tiles_refusal)};
            for (std::size_t i = 0; i < sizes.size(); ++i)
                if (tried.clears.at(i))
                    std::memset(wanted.data() + tried.outputs.at(i), 0, sizes.at(i));
            CHECK(target.run(world.lease.token, data, tried.outputs) == expected);
            if (expected == KHAOZ_OK) {
                CHECK(std::memcmp(data.data() + call::result, wanted.data() + call::result, sizes[0]) != 0);
                std::memcpy(wanted.data() + call::result, data.data() + call::result, sizes[0]);
            }
            CHECK(data == wanted);
        };
        for (const bool corner : {true, false}) {
            const call target{corner};
            check(target, {}, KHAOZ_OK);
            for (std::size_t i = 0; i < 3; ++i) {
                attempt shared;
                shared.clears.at(i) = false;
                shared.outputs.at(i) = call::context + 8;
                check(target, shared, KHAOZ_ERROR_INVALID_ARGUMENT);
                shared.outputs.at(i) = call::request + 8;
                if (!corner)
                    check(target, shared, KHAOZ_ERROR_INVALID_ARGUMENT);
                shared.outputs.at(i) = attempt{}.outputs.at(i) + 1;
                check(target, shared, KHAOZ_ERROR_INVALID_ARGUMENT);

                attempt mutual;
                const auto next = (i + 1) % 3;
                mutual.outputs.at(i) = mutual.outputs.at(next);
                mutual.clears.at(i) = mutual.clears.at(next) = false;
                check(target, mutual, KHAOZ_ERROR_INVALID_ARGUMENT);
            }
        }
        check({true, 2}, {}, KHAOZ_ERROR_INVALID_ARGUMENT);
        ++request.byte_size;
        check({false}, {}, KHAOZ_ERROR_INVALID_ARGUMENT);
        --request.byte_size;
        ++request.abi_version;
        check({false}, {}, KHAOZ_ERROR_UNSUPPORTED);
        --request.abi_version;
        --context.byte_size;
        check({true}, {}, KHAOZ_ERROR_INVALID_ARGUMENT);
        check({false}, {}, KHAOZ_ERROR_INVALID_ARGUMENT);
    }

    TEST_CASE("LatticeExportsKeepMissFailureRefusalAndTransportApart") {
        test::product_document document;
        auto world = document.publish_drafted(test::short_layer_world());
        auto context = world.context;
        khaoz_tiles_corner_result corner{};
        khaoz_tiles_height_result height{};
        khaoz_tiles_product_outcome outcome{};
        khaoz_tiles_refusal refusal{};
        const auto dirty = [](auto&... records) { (std::memset(&records, 0xa5, sizeof(records)), ...); };
        const auto lease = world.lease.token;
        const auto read = [&](std::int32_t plane) {
            dirty(corner, outcome, refusal);
            return test::with_hostile_fp([&] {
                return khaoz_tiles_read_corner(lease, &context, {0, 0, plane}, KHAOZ_TILES_CORNER_LEGACY, &corner,
                                               &outcome, &refusal);
            });
        };
        const auto sample = [&](float x) {
            dirty(height, outcome, refusal);
            const khaoz_tiles_height_request request{static_cast<std::uint32_t>(sizeof(request)),
                                                     khaoz_native_abi_version(), x, -0.5F, 0};
            return test::with_hostile_fp(
                [&] { return khaoz_tiles_sample_bilinear(lease, &context, &request, &height, &outcome, &refusal); });
        };

        CHECK(read(0) == KHAOZ_OK);
        CHECK(corner.legacy.height_cm == 1);
        CHECK(all_zero(corner.strict));
        CHECK(all_zero(outcome));
        CHECK(all_zero(refusal));
        CHECK(sample(100.5F) == KHAOZ_OK);
        CHECK(height.found == 1);
        CHECK(height.height_metres == 0.0F);
        CHECK(all_zero(outcome));

        CHECK(read(1) == KHAOZ_OK);
        CHECK(all_zero(corner));
        CHECK(all_zero(refusal));
        CHECK(outcome.kind == KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE);
        CHECK(outcome.parameter == KHAOZ_TILES_PARAMETER_PLANE);
        CHECK(sample(0.5F) == KHAOZ_OK);
        CHECK(all_zero(height));
        CHECK(all_zero(refusal));
        CHECK(outcome.kind == KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE);
        CHECK(outcome.field == KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS);
        CHECK(outcome.index == 1);

        const auto refused = [&](khaoz_status status) {
            CHECK(status == KHAOZ_OK);
            CHECK(refusal.reason == KHAOZ_TILES_WRONG_LINEAGE);
            CHECK(all_zero(outcome));
        };
        ++context.expected_lineage;
        refused(read(0));
        CHECK(all_zero(corner));
        refused(sample(0.5F));
        CHECK(all_zero(height));

        --context.expected_lineage;
        const auto stale = [&](khaoz_status status) {
            CHECK(status == KHAOZ_ERROR_STALE_HANDLE);
            CHECK(all_zero(outcome));
            CHECK(all_zero(refusal));
        };
        REQUIRE(world.lease.release() == KHAOZ_OK);
        stale(read(0));
        CHECK(all_zero(corner));
        stale(sample(0.5F));
        CHECK(all_zero(height));
    }
}
