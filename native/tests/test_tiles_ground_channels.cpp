#include "worlddata/tiles/ground_channel.hpp"
#include "worlddata/tiles/height_channel.hpp"

#include "common/fp_scope.hpp"
#include "doctest_shared_ptr.hpp"
#include "tiles_channel_frames.hpp"
#include "tiles_format_replay.hpp"
#include "tiles_ground_checks.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_world_replay.hpp"
#include "worlddata/common/sha256.hpp"
#include "worlddata/tiles/byte_codec.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <optional>
#include <ostream>
#include <span>
#include <string>
#include <string_view>
#include <vector>

#include <doctest/doctest.h>

namespace khaoz::worlddata::tiles::trace {
namespace {

/// A corner or a cell, counted from the southwest one of the requested region.
struct place {
    std::int32_t x, z;
};

template <class Channel> std::size_t index_of(place at) {
    return static_cast<std::size_t>(at.z + Channel::halo) * Channel::stride +
           static_cast<std::size_t>(at.x + Channel::halo);
}

template <class Channel> place place_of(std::size_t index) {
    return {static_cast<std::int32_t>(index % Channel::stride) - Channel::halo,
            static_cast<std::int32_t>(index / Channel::stride) - Channel::halo};
}

std::uint8_t flag(bool value) { return value ? 1 : 0; }

template <class Visit> void place_fields(place at, const Visit& visit) {
    visit(7, field_type::i32, "x", at.x);
    visit(8, field_type::i32, "z", at.z);
}

using sample_names = std::array<std::string_view, 8>;
constexpr sample_names legacy_names{"legacy.height_cm", "legacy.height_metres", "legacy.has_owner", "legacy.owner.rx",
                                    "legacy.owner.rz",  "legacy.source_plane",  "legacy.source_cm", "legacy.authored"};
constexpr sample_names strict_names{"strict.height_cm", "strict.height_metres", "strict.has_owner", "strict.owner.rx",
                                    "strict.owner.rz",  "strict.source_plane",  "strict.source_cm", "strict.authored"};

template <class Visit>
void sample_fields(const corner_sample& sample, std::uint32_t first, const sample_names& names, const Visit& visit) {
    const auto owner = sample.has_owner ? sample.owner : region_coord{};
    visit(first, field_type::i16, names[0], sample.height_cm);
    visit(first + 1, field_type::f32, names[1], sample.height_metres);
    visit(first + 2, field_type::boolean, names[2], flag(sample.has_owner));
    visit(first + 3, field_type::i32, names[3], owner.rx);
    visit(first + 4, field_type::i32, names[4], owner.rz);
    visit(first + 5, field_type::i32, names[5], sample.source_plane);
    visit(first + 6, field_type::i16, names[6], sample.source_cm);
    visit(first + 7, field_type::boolean, names[7], flag(sample.authored));
}

template <class Visit> void corner_fields(const corner_result& corner, const Visit& visit) {
    constexpr std::array<std::array<std::string_view, 2>, 4> inspected_names{{{"inspected0.rx", "inspected0.rz"},
                                                                              {"inspected1.rx", "inspected1.rz"},
                                                                              {"inspected2.rx", "inspected2.rz"},
                                                                              {"inspected3.rx", "inspected3.rz"}}};
    sample_fields(corner.legacy, 10, legacy_names, visit);
    sample_fields(corner.strict, 20, strict_names, visit);
    visit(30, field_type::u8, "availability", static_cast<std::uint8_t>(corner.availability));
    for (std::size_t i = 0; i < corner.inspected.size(); ++i) {
        const auto region = i < corner.inspected_count ? corner.inspected.at(i) : region_coord{};
        visit(31, field_type::i32, inspected_names.at(i)[0], region.rx);
        visit(32, field_type::i32, inspected_names.at(i)[1], region.rz);
    }
    visit(33, field_type::u8, "inspected_count", corner.inspected_count);
    const auto blocking =
        corner.availability == corner_availability::Available ? region_coord{} : corner.blocking_owner;
    visit(34, field_type::i32, "blocking_owner.rx", blocking.rx);
    visit(35, field_type::i32, "blocking_owner.rz", blocking.rz);
}

template <class Visit> void cell_fields(const cell_desc& cell, const Visit& visit) {
    visit(40, field_type::u16, "underlay", cell.underlay);
    visit(41, field_type::u16, "overlay", cell.overlay);
    visit(42, field_type::u8, "settings", cell.settings);
    visit(43, field_type::u8, "authored_shape", cell.authored_shape);
    visit(44, field_type::u8, "raw_rotation", cell.raw_rotation);
    visit(45, field_type::u8, "effective_cut", cell.effective_cut);
    visit(46, field_type::boolean, "split_sw_ne", flag(cell.split_sw_ne));
    visit(47, field_type::boolean, "drawable", flag(cell.drawable));
    visit(48, field_type::u32, "triangle_offset", cell.triangle_offset);
    visit(49, field_type::u32, "triangle_count", cell.triangle_count);
}

using vertex_names = std::array<std::string_view, 4>;

template <class Visit> void vertex_fields(const ground_vertex& vertex, const vertex_names& names, const Visit& visit) {
    visit(50, field_type::u8, names[0], static_cast<std::uint8_t>(vertex.label));
    visit(51, field_type::f32, names[1], vertex.local_metres.x);
    visit(52, field_type::f32, names[2], vertex.local_metres.y);
    visit(53, field_type::f32, names[3], vertex.local_metres.z);
}

template <class Visit> void triangle_fields(const ground_triangle& triangle, const Visit& visit) {
    vertex_fields(triangle.a, {"a.label", "a.x", "a.y", "a.z"}, visit);
    vertex_fields(triangle.b, {"b.label", "b.x", "b.y", "b.z"}, visit);
    vertex_fields(triangle.c, {"c.label", "c.x", "c.y", "c.z"}, visit);
    visit(54, field_type::boolean, "overlay", flag(triangle.overlay));
    visit(55, field_type::i32, "source.x", triangle.source.x);
    visit(56, field_type::i32, "source.z", triangle.source.z);
    visit(57, field_type::i32, "source.plane", triangle.source.plane);
    visit(58, field_type::u32, "ordinal", triangle.ordinal);
}

/// Every world has the planes of a Ground world and the known unloaded regions of a lattice world.
test::product_input read_channel_world(row_reader& input) {
    auto world = test::empty_world(integer(input));
    world.header.plane_height = single(input);
    world.header.tile_size = single(input);
    auto& unloaded = world.header.regions.emplace();
    for (auto left = input.count(8); left > 0; --left) {
        const auto rx = integer(input), rz = integer(input);
        unloaded.emplace_back(manifest_region{rx, rz, std::string("AbC")});
    }
    for (auto left = input.count(12); left > 0; --left) {
        const auto rx = integer(input), rz = integer(input);
        auto& body = world.residents.emplace_back(test::empty_region({rx, rz}, input.count(24)));
        for (auto& plane : body.planes) {
            plane.heights = read_ground_layer<std::int16_t>(input);
            plane.underlay = read_ground_layer<std::uint16_t>(input);
            plane.overlay = read_ground_layer<std::uint16_t>(input);
            plane.overlay_shape = read_ground_layer<std::uint8_t>(input);
            plane.overlay_rotation = read_ground_layer<std::uint8_t>(input);
            plane.settings = read_ground_layer<std::uint8_t>(input);
        }
    }
    return world;
}

/// The rows that the edit or the special case of a step touches, or one of each kind where it touches a whole seam.
std::vector<place> touched(std::uint32_t step) {
    switch (step) {
    case 23005:
    case 23006:
        return {{30, 64}, {30, 0}};
    case 23007:
    case 23008:
        return {{65, 0}, {64, 63}, {65, 63}, {65, 64}};
    case 23009: {
        std::vector<place> seam;
        for (std::int32_t z = 1; z <= 20; ++z) {
            seam.push_back({63, z});
            seam.push_back({64, z});
        }
        return seam;
    }
    case 23010:
        return {{5, 5}, {10, 10}, {11, 10}};
    case 23011:
        return {{20, 20}, {21, 20}, {-2, 30}, {-1, 30}};
    case 23012:
        return {{63, 0}, {0, 63}};
    case 23013:
        return {{8, 9}, {9, 9}};
    case 23014:
    case 23015:
        return {{20, -2}};
    case 23016:
    case 23017:
        return {{64, 63}, {63, 64}, {64, 64}};
    default:
        return {};
    }
}

/// The first, the last and a row on each seam, then what the step touches.
template <class Channel> std::vector<place> shown(std::uint32_t step) {
    constexpr std::int32_t inner = Channel::halo == ground_channel::halo ? 63 : 64;
    std::vector<place> places{
        {-Channel::halo, -Channel::halo}, {0, 0}, {inner, inner}, {65, 65}, {-1, 0}, {64, 0}, {0, -1}, {0, 64}};
    const auto more = touched(step);
    places.insert(places.end(), more.begin(), more.end());
    return places;
}

struct channel_step {
    std::uint32_t step;
    manifest_frame& rows;
    text_table corners, cells, triangles;
};

struct channel_query {
    std::uint32_t answer;
    region_coord region;
    std::int32_t plane;
};

template <class Channel, class Build>
std::shared_ptr<const Channel> built(const version& world, const channel_query& query, Build build) {
    const auto view = product_view_of(world, product_need::world);
    product_outcome outcome;
    auto channel = build(view, world.generation(), query.region, query.plane, outcome);
    REQUIRE_FALSE(outcome.failed());
    REQUIRE((channel != nullptr));
    CHECK(channel->generation == world.generation());
    return channel;
}

void add_channel(manifest_frame& rows, std::span<const std::size_t> counts, const std::string& bytes,
                 tile_origin origin) {
    std::uint32_t id = 1;
    for (const auto count : counts)
        rows.number(id++, field_type::u32, std::optional(static_cast<std::uint32_t>(count)));
    rows.digest(3, digest_hex(sha256(std::as_bytes(std::span(bytes)))));
    rows.signed_word(4, origin.x);
    rows.signed_word(5, origin.z);
    rows.number(6, field_type::f32, std::optional(origin.metres_per_tile));
}

void height_answer(const fp::FpScope& scope, const version& world, const channel_query& query, channel_step& out) {
    const auto channel =
        built<height_channel>(world, query, [&](auto&&... asked) { return build_height_channel(scope, asked...); });
    std::string bytes;
    for (std::size_t i = 0; i < channel->corners.size(); ++i) {
        const auto& corner = channel->corners[i];
        corner_fields(corner, field_digest{bytes});
        out.corners.add([&](const auto& visit) {
            visit(0, field_type::u32, "answer", query.answer);
            place_fields(place_of<height_channel>(i), visit);
            corner_fields(corner, visit);
        });
    }
    add_channel(out.rows, std::array{channel->corners.size()}, bytes, channel->origin);
    for (const auto at : shown<height_channel>(out.step)) {
        place_fields(at, field_frame{out.rows});
        corner_fields(channel->corners[index_of<height_channel>(at)], field_frame{out.rows});
    }
}

void ground_answer(const fp::FpScope& scope, const version& world, const channel_query& query, channel_step& out) {
    const auto channel =
        built<ground_channel>(world, query, [&](auto&&... asked) { return build_ground_channel(scope, asked...); });
    std::string bytes;
    for (const auto& cell : channel->cells)
        cell_fields(cell, field_digest{bytes});
    for (const auto& triangle : channel->triangles)
        triangle_fields(triangle, field_digest{bytes});
    const auto own = [&](const cell_desc& cell) {
        return channel->triangles.subspan(cell.triangle_offset, cell.triangle_count);
    };
    for (std::size_t i = 0; i < channel->cells.size(); ++i) {
        const auto& cell = channel->cells[i];
        const auto located = [&](const auto& visit) {
            visit(0, field_type::u32, "answer", query.answer);
            place_fields(place_of<ground_channel>(i), visit);
        };
        out.cells.add([&](const auto& visit) {
            located(visit);
            cell_fields(cell, visit);
        });
        for (const auto& triangle : own(cell))
            out.triangles.add([&](const auto& visit) {
                located(visit);
                triangle_fields(triangle, visit);
            });
    }
    add_channel(out.rows, std::array{channel->cells.size(), channel->triangles.size()}, bytes, channel->origin);
    for (const auto at : shown<ground_channel>(out.step)) {
        const auto& cell = channel->cells[index_of<ground_channel>(at)];
        place_fields(at, field_frame{out.rows});
        cell_fields(cell, field_frame{out.rows});
        for (const auto& triangle : own(cell))
            triangle_fields(triangle, field_frame{out.rows});
    }
}

} // namespace

void replay_ground_channels(const tile_command& step, row_sink& sink) {
    row_reader input(step.input.payload);
    const auto operation = input.word();
    REQUIRE((operation == 1 || operation == 2));
    REQUIRE(inventory_member(step.entry, "operation").string() == (operation == 1 ? "build-height" : "build-ground"));

    test::product_document document;
    std::vector<std::shared_ptr<const version>> worlds(input.count(20));
    for (auto& world : worlds)
        world = document.publish(read_channel_world(input)).snapshot;
    manifest_frame rows;
    channel_step out{step.input.step,
                     rows,
                     {step.input.step, "corners"},
                     {step.input.step, "cells"},
                     {step.input.step, "triangles"}};
    std::uint32_t answer = 0;
    for (const auto& world : worlds)
        for (row_reader queries(input.remaining()); !queries.remaining().empty(); ++answer) {
            const auto rx = integer(queries), rz = integer(queries), plane = integer(queries);
            (operation == 1 ? height_answer : ground_answer)(step.scope, *world, {answer, {rx, rz}, plane}, out);
        }
    sink.append(step, rows.encode(step.input.step));
}

} // namespace khaoz::worlddata::tiles::trace

namespace {
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;
using khaoz::worlddata::version;
using test::tile_index;

constexpr std::size_t tile_count = 4096;

const cell_desc& cell_at(const ground_channel& channel, std::int32_t x, std::int32_t z) {
    return channel.cells[trace::index_of<ground_channel>({x, z})];
}

std::string bytes_of(const cell_desc& cell) {
    std::string bytes;
    trace::cell_fields(cell, trace::field_digest{bytes});
    return bytes;
}

std::string bytes_of(const ground_triangle& triangle) {
    std::string bytes;
    trace::triangle_fields(triangle, trace::field_digest{bytes});
    return bytes;
}

/// The row of a region, measured from region (0, 0) at one metre per tile. Adding zero clears the sign of a zero.
ground_triangle from_centre(ground_triangle triangle, region_coord region) {
    for (auto* vertex : {&triangle.a, &triangle.b, &triangle.c}) {
        vertex->local_metres.x += 64.0F * static_cast<float>(region.rx);
        vertex->local_metres.z = vertex->local_metres.z - 64.0F * static_cast<float>(region.rz) + 0.0F;
    }
    return triangle;
}

/// Every cut and turn, with some void and some undrawn cells, over uneven ground.
region_block mixed_region(region_coord coord) {
    auto body = test::empty_region(coord);
    auto& plane = body.planes.front();
    auto& heights = plane.heights.emplace(tile_count);
    auto& underlay = plane.underlay.emplace(tile_count);
    auto& overlay = plane.overlay.emplace(tile_count);
    auto& shape = plane.overlay_shape.emplace(tile_count);
    auto& rotation = plane.overlay_rotation.emplace(tile_count);
    auto& settings = plane.settings.emplace(tile_count);
    const auto salt = coord.rx + 3 * coord.rz + 4;
    for (std::size_t i = 0; i < tile_count; ++i) {
        const auto value = i + 1009 * static_cast<std::size_t>(salt);
        heights[i] = static_cast<std::int16_t>(static_cast<int>(value * 37 % 991) - 400);
        underlay[i] = static_cast<std::uint16_t>(value % 7);
        overlay[i] = static_cast<std::uint16_t>(value % 3);
        shape[i] = static_cast<std::uint8_t>(value % 5);
        rotation[i] = static_cast<std::uint8_t>(value * 13);
        settings[i] = value % 11 == 0 ? tile_setting::NoDraw : tile_setting::FeatherOverlay;
    }
    return body;
}

struct channel_read {
    std::shared_ptr<const height_channel> height;
    std::shared_ptr<const ground_channel> ground;
    product_outcome height_outcome, ground_outcome;
};

channel_read read_channels(const version& world, region_coord region, std::int32_t plane = 0) {
    const khaoz::fp::FpScope scope;
    const auto view = product_view_of(world, product_need::world);
    channel_read read;
    read.height = build_height_channel(scope, view, 7, region, plane, read.height_outcome);
    read.ground = build_ground_channel(scope, view, 7, region, plane, read.ground_outcome);
    return read;
}

} // namespace

TEST_SUITE("tiles_ground_channels") {
    TEST_CASE("HaloCellsMatchTheNeighbourRegion") {
        auto input = test::empty_world();
        for (std::int32_t rz = -1; rz <= 1; ++rz)
            for (std::int32_t rx = -1; rx <= 1; ++rx)
                input.residents.push_back(mixed_region({rx, rz}));
        test::product_document document;
        const auto world = document.publish(input);
        const auto centre = read_channels(*world.snapshot, {0, 0}).ground;
        REQUIRE(centre);

        std::size_t compared = 0;
        for (const auto& body : input.residents) {
            const auto region = body.coord;
            if (region == region_coord{})
                continue;
            const auto neighbour = read_channels(*world.snapshot, region).ground;
            REQUIRE(neighbour);
            for (std::int32_t z = -2; z <= 65; ++z)
                for (std::int32_t x = -2; x <= 65; ++x) {
                    if (region_of(x, z) != region)
                        continue;
                    CAPTURE(x);
                    CAPTURE(z);
                    ++compared;
                    auto halo = cell_at(*centre, x, z),
                         core = cell_at(*neighbour, x - 64 * region.rx, z - 64 * region.rz);
                    const auto cut = centre->triangles.subspan(halo.triangle_offset, halo.triangle_count);
                    const auto own = neighbour->triangles.subspan(core.triangle_offset, core.triangle_count);
                    halo.triangle_offset = core.triangle_offset = 0;
                    REQUIRE((bytes_of(halo) == bytes_of(core)));
                    for (std::size_t i = 0; i < own.size(); ++i)
                        CHECK((bytes_of(from_centre(cut[i], {})) == bytes_of(from_centre(own[i], region))));
                }
        }
        CHECK(compared == 68 * 68 - 64 * 64);
    }

    TEST_CASE("AVoidCellKeepsItsKeys") {
        constexpr std::uint8_t walled = tile_setting::Blocked | tile_setting::FeatherOverlay,
                               hidden = tile_setting::Indoors | tile_setting::NoDraw;
        const auto ground = [](region_coord coord, std::size_t empty, std::size_t undrawn) {
            auto body = test::empty_region(coord);
            auto& plane = body.planes.front();
            auto& underlay = plane.underlay.emplace(tile_count, std::uint16_t{0});
            underlay[undrawn] = underlay[tile_index(7, 5)] = 9;
            plane.overlay.emplace(tile_count, std::uint16_t{0})[empty] = 6;
            (*plane.overlay)[undrawn] = 5;
            plane.overlay_shape.emplace(tile_count, tile_cut::Full)[empty] = tile_cut::CornerThreeQuarter;
            (*plane.overlay_shape)[undrawn] = tile_cut::DiagonalHalf;
            plane.overlay_rotation.emplace(tile_count, std::uint8_t{0})[empty] = 255;
            (*plane.overlay_rotation)[undrawn] = 254;
            plane.settings.emplace(tile_count, std::uint8_t{0})[empty] = walled;
            (*plane.settings)[undrawn] = hidden;
            return body;
        };
        auto input = test::empty_world();
        input.residents = {ground({0, 0}, tile_index(5, 5), tile_index(6, 5)),
                           ground({-1, 0}, tile_index(62, 5), tile_index(63, 5))};
        test::product_document document;
        const auto world = document.publish(input);
        const auto channel = read_channels(*world.snapshot, {0, 0}).ground;
        REQUIRE(channel);

        const auto empty = bytes_of(cell_desc{0, 6, walled, tile_cut::CornerThreeQuarter, 255, 0, false, false, 0, 0});
        const auto undrawn = bytes_of(cell_desc{9, 5, hidden, tile_cut::DiagonalHalf, 254, 0, false, false, 0, 0});
        CHECK((bytes_of(cell_at(*channel, 5, 5)) == empty));
        CHECK((bytes_of(cell_at(*channel, 6, 5)) == undrawn));
        CHECK((bytes_of(cell_at(*channel, -2, 5)) == empty));
        CHECK((bytes_of(cell_at(*channel, -1, 5)) == undrawn));
        const auto& drawn = cell_at(*channel, 7, 5);
        CHECK(drawn.drawable);
        CHECK(drawn.triangle_offset == 0);
        CHECK(channel->triangles.size() == drawn.triangle_count);
    }

    TEST_CASE("AFailedReadLeavesNoChannel") {
        auto input = test::empty_world();
        input.residents = {test::empty_region({0, 0}), test::empty_region({4, 0})};
        // Only a cell that draws nothing reaches this layer, so the cut itself does not fail.
        input.residents[0].planes.front().overlay.emplace(1, std::uint16_t{0});
        input.residents[1].planes.front().heights.emplace(1, std::int16_t{0});
        test::product_document document;
        const auto world = document.publish(input);

        const auto absent = read_channels(*world.snapshot, {0, 0}, 1);
        CHECK_FALSE(absent.height);
        CHECK_FALSE(absent.ground);
        for (const auto& outcome : {absent.height_outcome, absent.ground_outcome}) {
            CHECK(outcome.kind == KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE);
            CHECK(outcome.parameter == KHAOZ_TILES_PARAMETER_PLANE);
        }

        const auto keys = read_channels(*world.snapshot, {0, 0});
        CHECK(keys.height);
        CHECK_FALSE(keys.ground);
        CHECK(keys.ground_outcome.field == KHAOZ_TILES_OUTCOME_FIELD_OVERLAY);
        CHECK(keys.ground_outcome.index == 1U);

        const auto heights = read_channels(*world.snapshot, {4, 0});
        CHECK_FALSE(heights.height);
        CHECK(heights.ground);
        CHECK(heights.height_outcome.field == KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS);
        CHECK(heights.height_outcome.index == 1U);
    }

    TEST_CASE("AChannelOwnsItsRowsAndNoVersion") {
        std::weak_ptr<const version> world;
        channel_read read;
        {
            auto input = test::empty_world();
            auto& plane = input.residents.emplace_back(test::empty_region({0, 0})).planes.front();
            plane.heights.emplace(tile_count, std::int16_t{25});
            plane.underlay.emplace(tile_count, std::uint16_t{9});
            test::product_document document;
            const auto published = document.publish(input);
            world = published.snapshot;
            read = read_channels(*published.snapshot, {0, 0});
        }
        CHECK(world.expired());
        REQUIRE(read.height);
        REQUIRE(read.ground);
        CHECK(read.height->generation == 7);
        CHECK(read.ground->generation == 7);
        CHECK(read.height->corners[trace::index_of<height_channel>({63, 63})].strict.height_cm == 25);
        REQUIRE(read.ground->triangles.size() == 2 * tile_count);
        CHECK(read.ground->triangles.back().source.x == 63);
        CHECK(cell_at(*read.ground, 63, 63).underlay == 9);
    }
}
