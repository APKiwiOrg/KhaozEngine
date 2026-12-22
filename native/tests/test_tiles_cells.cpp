#include "worlddata/tiles/ground_triangles.hpp"

#include "common/fp_scope.hpp"
#include "fp_test_environment.hpp"
#include "tiles_format_replay.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_outcome_rows.hpp"
#include "tiles_product_fixture.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cfenv>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <limits>
#include <memory>
#include <optional>
#include <ostream>
#include <span>
#include <stdexcept>
#include <string>
#include <string_view>
#include <type_traits>
#include <vector>

#include <doctest/doctest.h>

namespace khaoz::worlddata::tiles::trace {
namespace {

std::int32_t integer(row_reader& input) { return std::bit_cast<std::int32_t>(input.word()); }

template <class T> std::optional<std::vector<T>> read_layer(row_reader& input) {
    const auto length = integer(input);
    if (length < 0)
        return std::nullopt;
    std::vector<T> values(static_cast<std::size_t>(length), static_cast<T>(input.word()));
    for (auto edits = input.count(8); edits > 0; --edits) {
        const auto index = input.word();
        values.at(index) = static_cast<T>(input.word());
    }
    return values;
}

test::product_input read_world(row_reader& input) {
    auto world = test::empty_world(integer(input));
    world.header.plane_height = std::bit_cast<float>(input.word());
    world.header.tile_size = std::bit_cast<float>(input.word());
    for (auto left = input.count(12); left > 0; --left) {
        const auto rx = integer(input), rz = integer(input);
        auto& body = world.residents.emplace_back(test::empty_region({rx, rz}, input.count(24)));
        for (auto& plane : body.planes) {
            plane.heights = read_layer<std::int16_t>(input);
            plane.underlay = read_layer<std::uint16_t>(input);
            plane.overlay = read_layer<std::uint16_t>(input);
            plane.overlay_shape = read_layer<std::uint8_t>(input);
            plane.overlay_rotation = read_layer<std::uint8_t>(input);
            plane.settings = read_layer<std::uint8_t>(input);
        }
    }
    return world;
}

tile_coord read_tile(row_reader& input) {
    const auto x = integer(input), z = integer(input);
    return {x, z, integer(input)};
}

void drawable_rows(const fp::FpScope&, const version& world, row_reader& input, manifest_frame& rows) {
    product_outcome outcome;
    const bool draws = is_drawable(product_view_of(world, product_need::world), read_tile(input), outcome);
    if (!add_failure(rows, outcome))
        rows.present_row(1, draws);
}

void cell_rows(const fp::FpScope& scope, const version& world, row_reader& input, manifest_frame& rows) {
    const bool include_no_draw = input.word() != 0;
    product_outcome outcome;
    std::array<ground_triangle, 4> triangles{};
    const auto cell = describe_ground(scope, world, read_tile(input), include_no_draw, triangles, outcome);
    if (add_failure(rows, outcome))
        return;
    const auto byte = [&](std::uint32_t id, std::uint8_t value) {
        rows.number(id, field_type::u8, std::optional(value));
    };
    rows.present_row(1, cell.drawable);
    rows.number(2, field_type::u16, std::optional(cell.underlay));
    byte(3, cell.settings);
    byte(4, cell.authored_shape);
    byte(5, cell.raw_rotation);
    rows.number(6, field_type::u16, std::optional(cell.overlay));
    byte(7, cell.effective_cut);
    rows.present_row(8, cell.split_sw_ne);
    rows.number(9, field_type::u32, std::optional(cell.triangle_count));
    for (const auto& triangle : std::span(triangles).first(cell.triangle_count)) {
        byte(10, static_cast<std::uint8_t>(triangle.a.label));
        byte(11, static_cast<std::uint8_t>(triangle.b.label));
        byte(12, static_cast<std::uint8_t>(triangle.c.label));
        rows.present_row(13, triangle.overlay);
    }
}

void position_rows(const fp::FpScope& scope, const version& world, row_reader& input, manifest_frame& rows) {
    const auto point = static_cast<lattice_point>(input.word());
    const auto tile = read_tile(input);
    const auto origin_x = integer(input), origin_z = integer(input);
    const auto view = product_view_of(world, product_need::world);
    product_outcome outcome;
    const auto at =
        locate_lattice_point(scope, view, tile, point, {origin_x, origin_z, view.geometry.tile_size}, outcome);
    if (add_failure(rows, outcome))
        return;
    rows.number(1, field_type::f32, std::optional(at.x));
    rows.number(2, field_type::f32, std::optional(at.y));
    rows.number(3, field_type::f32, std::optional(at.z));
}

struct cell_operation {
    std::string_view name;
    void (*rows)(const fp::FpScope&, const version&, row_reader&, manifest_frame&);
};
constexpr std::array<cell_operation, 3> operations{
    {{"is-drawable", drawable_rows}, {"describe-cell", cell_rows}, {"lattice-position", position_rows}}};

} // namespace

void replay_cells(const tile_command& step, row_sink& sink) {
    row_reader input(step.input.payload);
    const auto number = input.word();
    REQUIRE((number >= 1 && number <= operations.size()));
    const auto& operation = operations.at(number - 1);
    REQUIRE(inventory_member(step.entry, "operation").string() == operation.name);

    // Every world is published before the first query, so an earlier one answers as a retained read.
    test::product_document document;
    std::vector<std::shared_ptr<const version>> worlds(input.count(16));
    for (auto& world : worlds)
        world = document.publish(read_world(input)).snapshot;
    manifest_frame rows;
    for (const auto& world : worlds)
        for (row_reader queries(input.remaining()); !queries.remaining().empty();)
            operation.rows(step.scope, *world, queries, rows);
    sink.append(step, rows.encode(step.input.step));
}

} // namespace khaoz::worlddata::tiles::trace

namespace {
using namespace khaoz::worlddata::tiles;
using khaoz::worlddata::version;
namespace test = khaoz::test;

constexpr std::size_t tile_count = 4096;
constexpr std::int32_t last_origin = std::numeric_limits<std::int32_t>::max() - 63;
constexpr std::int32_t first_origin = std::numeric_limits<std::int32_t>::min();

constexpr std::size_t tile_index(std::size_t x, std::size_t z) { return z * 64 + x; }

region_block soil_region(region_coord coord) {
    auto body = test::empty_region(coord);
    body.planes.front().underlay.emplace(tile_count, std::uint16_t{9});
    return body;
}

template <class T> bool all_zero(const T& record) {
    return std::ranges::all_of(std::as_bytes(std::span(&record, 1)),
                               [](std::byte value) { return value == std::byte{0}; });
}

using position_words = std::array<std::uint32_t, 3>;
position_words raw_position(vec3 at) {
    return {std::bit_cast<std::uint32_t>(at.x), std::bit_cast<std::uint32_t>(at.y), std::bit_cast<std::uint32_t>(at.z)};
}

/// Three label digits and the overlay flag.
std::string spelled(const lattice_triangle& triangle) {
    std::string text;
    for (const auto label : {triangle.a, triangle.b, triangle.c})
        text.push_back(static_cast<char>('0' + static_cast<int>(label)));
    return text + (triangle.overlay ? '+' : '-');
}

template <class Request> Request request_at(khaoz_tiles_tile_coord tile) {
    Request request{};
    request.byte_size = static_cast<std::uint32_t>(sizeof(request));
    request.abi_version = KHAOZ_NATIVE_ABI_VERSION;
    request.tile = tile;
    return request;
}

/// The three exports behind one signature, with every argument placed in shared storage.
struct cells_call {
    static constexpr std::size_t context = 0, request = 64, buffers = 96, triangles = 128, result = 192, outcome = 256,
                                 refusal = 320, counts = 384, bytes = 448;
    using storage = std::array<std::byte, bytes>;
    using places = std::array<std::size_t, 4>;
    enum class kind : std::uint8_t { drawable, cell, position };

    kind target;

    [[nodiscard]] std::array<std::size_t, 4> sizes() const {
        const auto product = target == kind::drawable ? sizeof(std::uint8_t)
                             : target == kind::cell   ? sizeof(khaoz_tiles_cell_desc)
                                                      : sizeof(khaoz_tiles_vec3);
        return {product, sizeof(khaoz_tiles_product_outcome), sizeof(khaoz_tiles_refusal),
                target == kind::cell ? sizeof(khaoz_tiles_triangle_counts) : 0};
    }

    [[nodiscard]] khaoz_status run(khaoz_worldstore_token lease, storage& data, const places& outputs) const {
        const auto place = [&](std::size_t offset) -> void* { return data.data() + offset; };
        const auto* input = static_cast<const khaoz_tiles_read_context*>(place(context));
        auto* failure = static_cast<khaoz_tiles_product_outcome*>(place(outputs[1]));
        auto* denial = static_cast<khaoz_tiles_refusal*>(place(outputs[2]));
        if (target == kind::drawable)
            return khaoz_tiles_is_drawable(lease, input, {3, 3, 0}, static_cast<std::uint8_t*>(place(outputs[0])),
                                           failure, denial);
        if (target == kind::position)
            return khaoz_tiles_lattice_position(lease, input,
                                                static_cast<const khaoz_tiles_lattice_request*>(place(request)),
                                                static_cast<khaoz_tiles_vec3*>(place(outputs[0])), failure, denial);
        return khaoz_tiles_describe_cell(lease, input, static_cast<const khaoz_tiles_cell_request*>(place(request)),
                                         static_cast<khaoz_tiles_cell_desc*>(place(outputs[0])),
                                         static_cast<const khaoz_tiles_triangle_buffers*>(place(buffers)),
                                         static_cast<khaoz_tiles_triangle_counts*>(place(outputs[3])), failure, denial);
    }
};

} // namespace

TEST_SUITE("tiles_cells") {
    TEST_CASE("MissingOverlayKeepsAuthoredDiagonal") {
        auto input = test::empty_world();
        auto& plane = input.residents.emplace_back(soil_region({0, 0})).planes.front();
        auto& heights = plane.heights.emplace(tile_count, std::int16_t{0});
        auto& shape = plane.overlay_shape.emplace(tile_count, tile_cut::Full);
        auto& rotation = plane.overlay_rotation.emplace(tile_count, std::uint8_t{0});
        for (const std::size_t x : {10U, 20U}) {
            heights[tile_index(x + 1, 10)] = 30;
            heights[tile_index(x, 11)] = -30;
            heights[tile_index(x + 1, 11)] = 60;
            rotation[tile_index(x, 10)] = 253;
        }
        shape[tile_index(10, 10)] = tile_cut::DiagonalHalf;
        test::product_document document;
        const auto bare = document.publish(input);
        plane.overlay.emplace(tile_count, std::uint16_t{6});
        const auto overlaid = document.publish(input);

        const khaoz::fp::FpScope scope;
        std::string triangles;
        const auto describe = [&](const test::product_publication& world, tile_coord tile) {
            std::array<ground_triangle, 4> slots{};
            product_outcome outcome;
            const auto cell = describe_ground(scope, *world.snapshot, tile, false, slots, outcome);
            CHECK_FALSE(outcome.failed());
            CHECK(cell.drawable);
            CHECK(cell.raw_rotation == 253);
            triangles.clear();
            for (const auto& [a, b, c, overlay, source, ordinal] : std::span(slots).first(cell.triangle_count))
                triangles += spelled({a.label, b.label, c.label, overlay});
            return cell;
        };
        const auto half = describe(bare, {10, 10, 0});
        CHECK(half.authored_shape == tile_cut::DiagonalHalf);
        CHECK(half.effective_cut == tile_cut::Full);
        CHECK_FALSE(half.split_sw_ne);
        CHECK(triangles == "012+132+");
        const auto full = describe(bare, {20, 10, 0});
        CHECK(full.authored_shape == tile_cut::Full);
        CHECK(full.split_sw_ne);
        CHECK(triangles == "013+032+");
        const auto cut = describe(overlaid, {10, 10, 0});
        CHECK(cut.effective_cut == tile_cut::DiagonalHalf);
        CHECK_FALSE(cut.split_sw_ne);
        CHECK(triangles == "012-132+");
    }

    TEST_CASE("PureRulesCoverEveryShapeTurnAndSplit") {
        struct shape_row {
            std::uint8_t shape, turn;
            std::string_view split, other_split;
        };
        constexpr std::uint8_t unknown = 4;
        constexpr std::array rows{
            shape_row{tile_cut::Full, 1, "013+032+", "012+132+"},
            shape_row{unknown, 2, "013+032+", "012+132+"},
            shape_row{tile_cut::DiagonalHalf, 0, "013-032+", "012-132+"},
            shape_row{tile_cut::DiagonalHalf, 1, "013-032+", "012-132+"},
            shape_row{tile_cut::DiagonalHalf, 2, "013+032-", "012-132+"},
            shape_row{tile_cut::DiagonalHalf, 3, "013-032+", "012+132-"},
            shape_row{tile_cut::CornerQuarter, 0, "047+413-432-427-", "047+413-432-427-"},
            shape_row{tile_cut::CornerQuarter, 1, "276+613-601-670-", "276+613-601-670-"},
            shape_row{tile_cut::CornerQuarter, 2, "365+620-601-615-", "365+620-601-615-"},
            shape_row{tile_cut::CornerQuarter, 3, "154+420-432-453-", "154+420-432-453-"},
            shape_row{tile_cut::CornerThreeQuarter, 0, "047-413+432+427+", "047-413+432+427+"},
            shape_row{tile_cut::CornerThreeQuarter, 1, "276-613+601+670+", "276-613+601+670+"},
            shape_row{tile_cut::CornerThreeQuarter, 2, "365-620+601+615+", "365-620+601+615+"},
            shape_row{tile_cut::CornerThreeQuarter, 3, "154-420+432+453+", "154-420+432+453+"},
        };
        constexpr lattice_triangle unused{lattice_point::MidW, lattice_point::MidW, lattice_point::MidW, true};
        const auto cut_into = [&](cell_cut cut, bool sw_ne) {
            std::array<lattice_triangle, 4> slots{unused, unused, unused, unused};
            const auto count = triangulate(cut, sw_ne, slots);
            std::string text;
            for (std::size_t i = 0; i < slots.size(); ++i)
                if (i < count)
                    text += spelled(slots.at(i));
                else
                    CHECK(spelled(slots.at(i)) == spelled(unused));
            return text;
        };
        for (const auto& row : rows)
            for (const unsigned raw : {0U, 252U}) {
                CAPTURE(unsigned{row.shape});
                CAPTURE(unsigned{row.turn});
                const cell_cut cut{row.shape, static_cast<std::uint8_t>(row.turn + raw)};
                CHECK(cut_into(cut, true) == row.split);
                CHECK(cut_into(cut, false) == row.other_split);
                const bool half = row.shape == tile_cut::DiagonalHalf;
                CHECK(split_sw_ne({0, 1, -1, 2}, cut) == (!half || row.turn % 2 == 0));
                CHECK(split_sw_ne({0, 1, -1, 3}, cut) == (half && row.turn % 2 == 0));
            }
        constexpr auto highest = std::numeric_limits<std::int16_t>::max();
        constexpr auto lowest = std::numeric_limits<std::int16_t>::min();
        CHECK(split_sw_ne({highest, highest, lowest, lowest}, {}));
        CHECK_FALSE(split_sw_ne({highest, highest - 1, lowest, lowest}, {}));
    }

    TEST_CASE("SharedCornersKeepTheirBitsFarFromTheOrigin") {
        const khaoz::fp::FpScope scope;
        const auto uneven = [](region_coord coord) {
            auto body = soil_region(coord);
            auto& heights = body.planes.front().heights.emplace(tile_count, std::int16_t{0});
            heights[tile_index(63, 5)] = 13;
            heights[tile_index(63, 6)] = 211;
            heights[tile_index(0, 5)] = 157;
            heights[tile_index(0, 6)] = 187;
            body.planes.front().overlay.emplace(tile_count, std::uint16_t{6});
            body.planes.front().overlay_shape.emplace(tile_count, tile_cut::CornerQuarter);
            return body;
        };
        auto input = test::empty_world();
        input.header.tile_size = 1.3F;
        input.residents = {uneven({0, 0}), uneven({1, 0}), uneven(region_of(last_origin - 64, first_origin)),
                           uneven(region_of(last_origin, first_origin))};
        test::product_document document;
        const auto world = document.publish(input);
        const auto at = [&](tile_coord tile, lattice_point point, tile_origin origin) {
            return raw_position(lattice_position(scope, *world.snapshot, tile, point, origin));
        };
        constexpr tile_origin home{0, 0, 1.3F}, distant{last_origin - 64, first_origin, 1.3F};
        constexpr tile_coord home_tile{63, 5, 0}, distant_tile{last_origin - 1, first_origin + 5, 0};
        for (unsigned label = 0; label < 8; ++label) {
            CAPTURE(label);
            const auto point = static_cast<lattice_point>(label);
            CHECK(at(distant_tile, point, distant) == at(home_tile, point, home));
        }
        CHECK(at(home_tile, lattice_point::Se, home) == raw_position({64.0F * 1.3F, 157.0F * 0.01F, -5.0F * 1.3F}));
        CHECK(at({64, 5, 0}, lattice_point::Sw, home) == at(home_tile, lattice_point::Se, home));
        CHECK(at({64, 5, 0}, lattice_point::Nw, home) == at(home_tile, lattice_point::Ne, home));
        CHECK(at({64, 5, 0}, lattice_point::MidW, home) == at(home_tile, lattice_point::MidE, home));
        CHECK(at({0, 0, 0}, lattice_point::Sw, home) == raw_position({0.0F, 0.0F, -0.0F}));

        std::array<ground_triangle, 4> triangles{};
        product_outcome outcome;
        const auto cell = describe_ground(scope, *world.snapshot, distant_tile, false, triangles, outcome);
        REQUIRE_FALSE(outcome.failed());
        REQUIRE(cell.triangle_count == 4);
        CHECK(cell.triangle_offset == 0);
        for (std::uint32_t i = 0; i < 4; ++i) {
            const auto& triangle = triangles.at(i);
            CHECK(triangle.ordinal == i);
            CHECK(triangle.source.x == distant_tile.x);
            CHECK(triangle.source.z == distant_tile.z);
            for (const auto& vertex : {triangle.a, triangle.b, triangle.c})
                CHECK(raw_position(vertex.local_metres) == at(distant_tile, vertex.label, distant));
        }

        input.residents.front().planes.front().heights.emplace(tile_index(63, 6), std::int16_t{13});
        const auto shortened = document.publish(input);
        const auto place = [&](lattice_point point) {
            return raw_position(lattice_position(scope, *shortened.snapshot, home_tile, point, home));
        };
        CHECK(place(lattice_point::Sw) == at(home_tile, lattice_point::Sw, home));
        CHECK_THROWS_AS(static_cast<void>(place(lattice_point::Nw)), std::out_of_range);
        CHECK_THROWS_AS(static_cast<void>(place(lattice_point::MidW)), std::out_of_range);
    }

    TEST_CASE("FirstUnreadableLayerEndsTheCell") {
        const khaoz::fp::FpScope scope;
        constexpr std::int32_t tile = 65, east = 66, north = 129, northeast = 130;
        constexpr std::size_t corners = northeast + 1;
        struct layer_lengths {
            std::size_t underlay, settings, heights, shape, rotation, overlay;
            khaoz_tiles_outcome_field field;
            std::int32_t index;
        };
        constexpr std::array stages{
            layer_lengths{tile, tile, tile, tile, tile, tile, KHAOZ_TILES_OUTCOME_FIELD_UNDERLAY, tile},
            layer_lengths{east, tile, tile, tile, tile, tile, KHAOZ_TILES_OUTCOME_FIELD_SETTINGS, tile},
            layer_lengths{east, east, tile, tile, tile, tile, KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS, tile},
            layer_lengths{east, east, east, tile, tile, tile, KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS, east},
            layer_lengths{east, east, north, tile, tile, tile, KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS, north},
            layer_lengths{east, east, northeast, tile, tile, tile, KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS, northeast},
            layer_lengths{east, east, corners, 0, tile, tile, KHAOZ_TILES_OUTCOME_FIELD_OVERLAY_SHAPE, tile},
            layer_lengths{east, east, corners, east, tile, tile, KHAOZ_TILES_OUTCOME_FIELD_OVERLAY_ROTATION, tile},
            layer_lengths{east, east, corners, east, east, tile, KHAOZ_TILES_OUTCOME_FIELD_OVERLAY, tile},
            layer_lengths{east, tile_count + 1, corners, east, east, east, KHAOZ_TILES_OUTCOME_FIELD_NONE, 0},
        };
        enum class ground : std::uint8_t { drawn, none, hidden };
        test::product_document document;
        product_outcome outcome;
        std::array<ground_triangle, 4> triangles{};
        const auto publish = [&](const layer_lengths& lengths, ground kind) {
            auto input = test::empty_world();
            auto& plane = input.residents.emplace_back(test::empty_region({0, 0})).planes.front();
            plane.underlay.emplace(lengths.underlay, static_cast<std::uint16_t>(kind == ground::none ? 0 : 9));
            plane.settings.emplace(lengths.settings,
                                   static_cast<std::uint8_t>(kind == ground::hidden ? tile_setting::NoDraw : 0));
            plane.heights.emplace(lengths.heights, std::int16_t{0});
            plane.overlay_shape.emplace(lengths.shape, tile_cut::Full);
            plane.overlay_rotation.emplace(lengths.rotation, std::uint8_t{0});
            plane.overlay.emplace(lengths.overlay, std::uint16_t{0});
            return document.publish(input).snapshot;
        };
        const auto cut = [&](const version& world, bool include_no_draw) {
            outcome = {};
            triangles.front().ordinal = 7;
            return describe_ground(scope, world, {1, 1, 0}, include_no_draw, triangles, outcome);
        };
        const auto reached = [](khaoz_tiles_outcome_field field, std::int32_t index) {
            if (field == KHAOZ_TILES_OUTCOME_FIELD_NONE)
                return product_outcome{};
            return product_outcome{KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE,
                                   KHAOZ_TILES_PARAMETER_NONE,
                                   field,
                                   region_coord{0, 0},
                                   0,
                                   index};
        };
        for (std::size_t stage = 0; stage < stages.size(); ++stage) {
            CAPTURE(stage);
            const auto& lengths = stages.at(stage);
            const auto world = publish(lengths, ground::drawn);
            const auto cell = cut(*world, false);
            CHECK((outcome == reached(lengths.field, lengths.index)));
            const bool drawn = lengths.field == KHAOZ_TILES_OUTCOME_FIELD_NONE;
            CHECK(cell.drawable == drawn);
            CHECK(cell.underlay == (drawn ? 9 : 0));
            CHECK(triangles.front().ordinal == (drawn ? 0 : 7));

            outcome = {};
            const auto view = product_view_of(*world, product_need::world);
            CHECK(is_drawable(view, {1, 1, 0}, outcome) == (stage > 1));
            CHECK((outcome == (stage > 1 ? product_outcome{} : reached(lengths.field, lengths.index))));
        }

        const auto& short_settings = stages[1];
        static_cast<void>(cut(*publish(short_settings, ground::drawn), true));
        CHECK((outcome == reached(KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS, tile)));
        const auto empty = cut(*publish(short_settings, ground::none), false);
        CHECK_FALSE(outcome.failed());
        CHECK((!empty.drawable && empty.underlay == 0 && empty.settings == 0));
        const auto hidden = cut(*publish(stages[2], ground::hidden), false);
        CHECK_FALSE(outcome.failed());
        CHECK((!hidden.drawable && hidden.underlay == 9 && hidden.settings == tile_setting::NoDraw));
        CHECK(hidden.triangle_count == 0);
    }

    TEST_CASE("CellExportsLeaveSharedStorageAloneAndClearTheRest") {
        using call = cells_call;
        using enum cells_call::kind;
        auto input = test::empty_world();
        auto& plane = input.residents.emplace_back(soil_region({0, 0})).planes.front();
        plane.heights.emplace(tile_count, std::int16_t{25});
        plane.overlay.emplace(tile_count, std::uint16_t{6});
        plane.overlay_shape.emplace(tile_count, tile_cut::CornerQuarter);
        test::product_document document;
        const auto world = document.publish(input);
        auto context = world.context;
        auto cell_input = request_at<khaoz_tiles_cell_request>({3, 3, 0});
        auto position_input = request_at<khaoz_tiles_lattice_request>({3, 3, 0});
        struct attempt {
            call::places outputs{call::result, call::outcome, call::refusal, call::counts};
            std::array<bool, 4> clears{true, true, true, true};
            std::size_t triangles = call::triangles;
            std::uint32_t capacity = 4, reserved = 0;
            bool null_triangles = false;
        };
        const auto check = [&](const call& target, const attempt& tried, khaoz_status expected) {
            CAPTURE(static_cast<unsigned>(target.target));
            CAPTURE(tried.outputs[0]);
            CAPTURE(tried.outputs[1]);
            CAPTURE(tried.outputs[2]);
            CAPTURE(tried.outputs[3]);
            CAPTURE(tried.triangles);
            call::storage data;
            data.fill(std::byte{0xa5});
            void* rows = data.data() + tried.triangles;
            const khaoz_tiles_triangle_buffers buffers{
                tried.null_triangles ? nullptr : static_cast<khaoz_tiles_lattice_triangle*>(rows), tried.capacity,
                tried.reserved};
            std::memcpy(data.data() + call::context, &context, sizeof(context));
            if (target.target == position)
                std::memcpy(data.data() + call::request, &position_input, sizeof(position_input));
            else
                std::memcpy(data.data() + call::request, &cell_input, sizeof(cell_input));
            std::memcpy(data.data() + call::buffers, &buffers, sizeof(buffers));
            auto wanted = data;
            const auto sizes = target.sizes();
            for (std::size_t i = 0; i < sizes.size(); ++i)
                if (tried.clears.at(i))
                    std::memset(wanted.data() + tried.outputs.at(i), 0, sizes.at(i));
            CHECK(target.run(world.lease.token, data, tried.outputs) == expected);
            if (expected == KHAOZ_OK) {
                const auto product = [&](std::size_t offset, std::size_t size) {
                    CHECK(std::memcmp(data.data() + offset, wanted.data() + offset, size) != 0);
                    std::memcpy(wanted.data() + offset, data.data() + offset, size);
                };
                product(call::result, sizes[0]);
                if (target.target == cell) {
                    product(call::counts, sizes[3]);
                    product(call::triangles, 4 * sizeof(khaoz_tiles_lattice_triangle));
                }
            }
            CHECK(data == wanted);
        };
        for (const auto kind : {drawable, cell, position}) {
            const call target{kind};
            check(target, {}, KHAOZ_OK);
            const std::size_t outputs = kind == cell ? 4 : 3;
            for (std::size_t i = 0; i < outputs; ++i) {
                attempt shared;
                shared.clears.at(i) = false;
                const auto refuse_at = [&](std::size_t offset) {
                    shared.outputs.at(i) = offset;
                    check(target, shared, KHAOZ_ERROR_INVALID_ARGUMENT);
                };
                refuse_at(call::context + 8);
                if (kind != drawable)
                    refuse_at(call::request + 8);
                if (kind == cell) {
                    refuse_at(call::buffers + 8);
                    refuse_at(call::triangles + 8);
                }
                if (kind != drawable || i != 0)
                    refuse_at(attempt{}.outputs.at(i) + 1);

                attempt mutual;
                const auto next = (i + 1) % outputs;
                mutual.outputs.at(i) = mutual.outputs.at(next);
                mutual.clears.at(i) = mutual.clears.at(next) = false;
                check(target, mutual, KHAOZ_ERROR_INVALID_ARGUMENT);
            }
        }

        const auto refuse_buffers = [&](auto change) {
            attempt broken;
            change(broken);
            check({cell}, broken, KHAOZ_ERROR_INVALID_ARGUMENT);
        };
        for (const auto offset : {call::context, call::request, call::buffers})
            refuse_buffers([&](attempt& broken) { broken.triangles = offset; });
        refuse_buffers([](attempt& broken) { broken.null_triangles = true; });
        refuse_buffers([](attempt& broken) { broken.reserved = 1; });

        const auto refuse_request = [&](auto& value, auto broken, const call& target, khaoz_status expected) {
            const auto kept = value;
            value = static_cast<std::remove_reference_t<decltype(value)>>(broken);
            check(target, {}, expected);
            value = kept;
        };
        refuse_request(cell_input.include_no_draw, 2, {cell}, KHAOZ_ERROR_INVALID_ARGUMENT);
        refuse_request(cell_input.reserved[2], 1, {cell}, KHAOZ_ERROR_INVALID_ARGUMENT);
        refuse_request(cell_input.byte_size, sizeof(cell_input) + 1, {cell}, KHAOZ_ERROR_INVALID_ARGUMENT);
        refuse_request(cell_input.abi_version, KHAOZ_NATIVE_ABI_VERSION + 1, {cell}, KHAOZ_ERROR_UNSUPPORTED);
        refuse_request(position_input.reserved[2], 1, {position}, KHAOZ_ERROR_INVALID_ARGUMENT);
        refuse_request(position_input.byte_size, sizeof(position_input) - 1, {position}, KHAOZ_ERROR_INVALID_ARGUMENT);
        refuse_request(position_input.abi_version, KHAOZ_NATIVE_ABI_VERSION + 1, {position}, KHAOZ_ERROR_UNSUPPORTED);
        for (const auto kind : {drawable, cell, position})
            refuse_request(context.byte_size, sizeof(context) - 1, {kind}, KHAOZ_ERROR_INVALID_ARGUMENT);

        khaoz_tiles_cell_desc described{};
        khaoz_tiles_triangle_counts counted{};
        khaoz_tiles_product_outcome outcome{};
        khaoz_tiles_refusal refusal{};
        const auto dirty = [](auto&... records) { (std::memset(&records, 0xa5, sizeof(records)), ...); };
        dirty(described, counted, outcome, refusal);
        CHECK(khaoz_tiles_describe_cell(world.lease.token, &context, &cell_input, &described, nullptr, &counted,
                                        &outcome, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK((all_zero(described) && all_zero(counted) && all_zero(outcome) && all_zero(refusal)));
    }

    TEST_CASE("CellExportsKeepCapacityFailureAndRefusalApart") {
        auto input = test::short_layer_world();
        auto& plane = input.residents.front().planes.front();
        plane.underlay.emplace(tile_count, std::uint16_t{9})[tile_index(0, 1)] = 0;
        plane.overlay.emplace(tile_count, std::uint16_t{6});
        plane.heights.emplace(tile_index(0, 63), std::int16_t{25});
        const auto shapeless = input;
        plane.overlay_shape.emplace(tile_count, tile_cut::CornerQuarter);
        test::product_document document;
        const auto cut = document.publish(input);
        auto broken = document.publish(shapeless);

        const test::RestoreFpEnvironment restore;
        test::set_upward_with_flush();
        const auto hostile = test::observe_fp();
        std::uint8_t draws{};
        khaoz_tiles_vec3 position{};
        khaoz_tiles_cell_desc cell{};
        std::array<khaoz_tiles_lattice_triangle, 5> rows{};
        khaoz_tiles_triangle_counts counts{};
        khaoz_tiles_product_outcome outcome{};
        khaoz_tiles_refusal refusal{};
        const auto called = [&](auto run) {
            const auto dirty = [](auto&... records) { (std::memset(&records, 0xa5, sizeof(records)), ...); };
            dirty(draws, position, cell, rows, counts, outcome, refusal);
            const auto flags = test::seed_fp_exceptions();
            const khaoz_status status = run();
            CHECK(std::fetestexcept(FE_ALL_EXCEPT) == flags);
            const auto after = test::observe_fp();
            CHECK(after.rounding == hostile.rounding);
            CHECK(after.midpoint == hostile.midpoint);
            CHECK(after.subnormal_input == hostile.subnormal_input);
            CHECK(after.subnormal_output == hostile.subnormal_output);
            return status;
        };
        const auto drawable_at = [&](const test::product_publication& world, khaoz_tiles_tile_coord tile) {
            return called([&] {
                return khaoz_tiles_is_drawable(world.lease.token, &world.context, tile, &draws, &outcome, &refusal);
            });
        };
        const auto position_at = [&](const test::product_publication& world, khaoz_tiles_tile_coord tile) {
            auto request = request_at<khaoz_tiles_lattice_request>(tile);
            request.point = static_cast<std::uint8_t>(KHAOZ_TILES_LATTICE_MID_E);
            return called([&] {
                return khaoz_tiles_lattice_position(world.lease.token, &world.context, &request, &position, &outcome,
                                                    &refusal);
            });
        };
        const auto cell_at = [&](const test::product_publication& world, khaoz_tiles_tile_coord tile,
                                 std::uint32_t capacity) {
            const auto request = request_at<khaoz_tiles_cell_request>(tile);
            return called([&] {
                const khaoz_tiles_triangle_buffers buffers{capacity == 0 ? nullptr : rows.data(), capacity, 0};
                return khaoz_tiles_describe_cell(world.lease.token, &world.context, &request, &cell, &buffers, &counts,
                                                 &outcome, &refusal);
            });
        };
        const auto untouched = [&](std::size_t from) {
            return std::ranges::all_of(std::as_bytes(std::span(rows).subspan(from)),
                                       [](std::byte value) { return value == std::byte{0xa5}; });
        };

        CHECK(drawable_at(cut, {0, 0, 0}) == KHAOZ_OK);
        CHECK((draws == 1 && all_zero(outcome) && all_zero(refusal)));
        CHECK(drawable_at(cut, {0, 1, 0}) == KHAOZ_OK);
        CHECK((draws == 0 && all_zero(outcome) && all_zero(refusal)));
        CHECK(position_at(cut, {3, 5, 0}) == KHAOZ_OK);
        CHECK((position.x == 4.0F && position.y == 0.25F && position.z == -5.5F));
        CHECK((all_zero(outcome) && all_zero(refusal)));

        CHECK(cell_at(cut, {0, 0, 0}, 4) == KHAOZ_OK);
        CHECK((cell.triangle_count == 4 && counts.triangles_written == 4 && counts.triangles_required == 4));
        CHECK((untouched(4) && all_zero(outcome) && all_zero(refusal)));
        for (const std::uint32_t capacity : {3U, 0U}) {
            CHECK(cell_at(cut, {0, 0, 0}, capacity) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
            CHECK((counts.triangles_written == 0 && counts.triangles_required == 4));
            CHECK((untouched(0) && all_zero(cell) && all_zero(outcome) && all_zero(refusal)));
        }
        CHECK(cell_at(cut, {0, 1, 0}, 0) == KHAOZ_OK);
        CHECK((all_zero(cell) && all_zero(counts) && all_zero(outcome) && all_zero(refusal)));

        CHECK(cell_at(broken, {0, 0, 0}, 4) == KHAOZ_OK);
        CHECK(outcome.kind == KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE);
        CHECK(outcome.field == KHAOZ_TILES_OUTCOME_FIELD_OVERLAY_SHAPE);
        CHECK((untouched(0) && all_zero(cell) && all_zero(counts) && all_zero(refusal)));
        CHECK(position_at(broken, {0, 62, 0}) == KHAOZ_OK);
        CHECK((outcome.field == KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS && outcome.index == 4033));
        CHECK((all_zero(position) && all_zero(refusal)));
        CHECK(drawable_at(broken, {0, 0, 1}) == KHAOZ_OK);
        CHECK(outcome.parameter == KHAOZ_TILES_PARAMETER_PLANE);
        CHECK((draws == 0 && all_zero(refusal)));

        ++broken.context.expected_lineage;
        const auto refused = [&](khaoz_status status, const auto& product) {
            CHECK(status == KHAOZ_OK);
            CHECK(refusal.reason == KHAOZ_TILES_WRONG_LINEAGE);
            CHECK((all_zero(outcome) && all_zero(product)));
        };
        refused(drawable_at(broken, {0, 0, 0}), draws);
        refused(position_at(broken, {0, 0, 0}), position);
        refused(cell_at(broken, {0, 0, 0}, 4), cell);
        CHECK((all_zero(counts) && untouched(0)));
    }
}
