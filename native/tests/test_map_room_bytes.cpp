#include "map_room_growth_scene.hpp"
#include "worlddata/map/filled.hpp"
#include "worlddata/map/membership_byte_sizes.hpp"
#include "worlddata/map/membership_demands.hpp"
#include "worlddata/map/membership_prepared_view.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstddef>
#include <cstdint>
#include <stdexcept>
#include <string_view>
#include <variant>

namespace {

namespace map = khaoz::worlddata::map;
namespace charge = map::membership_byte_sizes;

struct phase_bytes {
    std::size_t plan, construction;

    bool operator==(const phase_bytes&) const = default;
};

struct byte_line {
    std::string_view thing;
    phase_bytes managed, native, counted;
};

constexpr auto patch_selection = charge::rank + charge::selected_patch + charge::tree_links;
constexpr auto ceiling_row = charge::rank + charge::tree_links;
constexpr auto patch_product = charge::rank + charge::patch_product;
constexpr auto cell_index = charge::rank + charge::cell_index_root + 2 * charge::cell_index_node;
constexpr auto corner = charge::exact_point + charge::lattice_address + charge::float3;
constexpr auto face = charge::ground_face + charge::paint_coverage;
constexpr auto posed_corner = charge::exact_point + charge::float3;
constexpr auto association = charge::cell_demand + charge::bound;
constexpr auto footprint = charge::bound_demand + charge::footprint + charge::rank;
constexpr auto opened_cell = charge::opening + 2 * charge::triangle;
constexpr auto portal = charge::portal + charge::rank;
constexpr auto band_node = charge::band_entry + charge::tree_links;
constexpr auto band = charge::rank + charge::band + band_node + charge::shared_control;
constexpr auto band_segment = charge::band_segment + charge::exact_point;
constexpr auto prism = charge::rank + charge::prism;
constexpr auto ring_corner = charge::exact_xz + charge::polygon_edge;

/// The managed and the native numbers are those of the table in native/README.md.
constexpr std::array byte_lines{
    byte_line{"acquired patch", {256, 0}, {0, 0}, {0, 0}},
    byte_line{
        "touched patch",
        {2944, 920},
        {1640, 688},
        {map::membership_patch_demands::row_bytes + patch_selection + charge::cell_mask, patch_product + ceiling_row}},
    byte_line{"selected cell", {0, 716}, {0, 304}, {0, charge::cell_product}},
    byte_line{"selected cell, posed", {0, 716}, {0, 512}, {0, charge::cell_product + cell_index}},
    byte_line{"legacy chart", {0, 1664}, {0, 1368}, {0, charge::legacy_chart + 4 * charge::triangle}},
    byte_line{"face", {0, 448}, {0, 206}, {0, face + 2 * corner}},
    byte_line{"face, posed", {0, 448}, {0, 358}, {0, face + 2 * corner + charge::ground_face + 2 * posed_corner}},
    byte_line{"raised face", {0, 416}, {0, 328}, {0, charge::triangle}},
    byte_line{"association", {32, 72}, {16, 56}, {charge::cell_demand, association + charge::opening_cell}},
    byte_line{"footprint", {128, 1152}, {56, 216}, {charge::bound_demand, footprint}},
    byte_line{"footprint cell", {0, 468}, {0, 128}, {0, charge::cell_polygon}},
    byte_line{"opening", {128, 192}, {0, 24}, {0, charge::rank + charge::opening_plane}},
    byte_line{"opened cell, two triangles", {0, 984}, {0, 720}, {0, opened_cell}},
    byte_line{"portal", {128, 320}, {0, 112}, {0, portal}},
    byte_line{"portal interval", {0, 232}, {0, 168}, {0, charge::portal_line}},
    byte_line{"band", {128, 192}, {80, 160}, {charge::record_reference + charge::tree_links, band}},
    byte_line{"band segment", {0, 648}, {0, 640}, {0, band_segment}},
    byte_line{"prism", {128, 192}, {24, 160}, {charge::prism_storey, prism + charge::id}},
    byte_line{"ring of three corners", {0, 371}, {0, 206}, {0, charge::polygon + 3 * ring_corner}},
    byte_line{"further ring corner", {0, 97}, {0, 34}, {0, ring_corner}},
    byte_line{"other record", {128, 192}, {0, 8}, {0, charge::rank}},
};

std::size_t shape(std::size_t corners, std::size_t faces) { return (corners * corner + faces * face + 7) / 8 * 8; }

std::size_t grown_bytes(std::string_view thing, std::size_t count) {
    const auto cells = count * (charge::cell_product + charge::cell_demand);
    const auto corners = 65 * (count / 64 + 1);
    const auto placed = corners * posed_corner + 2 * count * charge::ground_face + count * cell_index;
    const auto spans = count * 4 * charge::triangle;
    constexpr auto chain_portal = portal + charge::portal_line;
    constexpr auto box = charge::polygon + 4 * ring_corner;
    if (thing == "patches" || thing == "surfaces" || thing == "storeys" || thing == "limited" || thing == "roofs")
        return 0;
    if (thing == "touched")
        return cells + count * (patch_product + shape(4, 2));
    if (thing == "cells")
        return cells + shape(corners, 2 * count);
    if (thing == "raised")
        return cells + shape(corners, 2 * count) + spans + count * charge::bound;
    if (thing == "posed")
        return cells + shape(corners, 2 * count) + placed;
    if (thing == "posed-raised")
        return cells + shape(corners, 2 * count) + placed + spans;
    if (thing == "charts")
        return cells + count * (charge::fallback_cell + cell_index + charge::legacy_chart) + spans;
    if (thing == "faces")
        return shape(4 * count, 4 * count);
    if (thing == "footprints")
        return count * (footprint + charge::cell_polygon);
    if (thing == "bounds")
        return count * (footprint + charge::cell_polygon + association);
    if (thing == "slots")
        return count * charge::cell_polygon;
    if (thing == "openings")
        return count * (charge::rank + charge::opening_plane);
    if (thing == "opened")
        return cells + count * (charge::bound + opened_cell);
    if (thing == "portals")
        return count * chain_portal;
    if (thing == "intervals")
        return count * charge::portal_line;
    if (thing == "bands")
        return count * (chain_portal + band + charge::band_segment);
    if (thing == "segments")
        return count * band_segment;
    if (thing == "rooms")
        return count * (charge::rank + prism + box);
    if (thing == "rings")
        return count * box;
    if (thing == "corners" || thing == "posed-corners")
        return count * ring_corner;
    if (thing == "spaces" || thing == "links")
        return count * charge::rank;
    throw std::invalid_argument("unknown thing");
}

} // namespace

TEST_SUITE("map_roofs") {

    TEST_CASE("nothing in a room takes more bytes than the managed reader in either phase") {
        for (const auto& line : byte_lines) {
            CAPTURE(line.thing);
            CHECK(line.counted == line.native);
            CHECK(line.native.plan <= line.managed.plan);
            CHECK(line.native.construction <= line.managed.construction);
        }
    }

    TEST_CASE("a growing scene takes the bytes of its things and no more than the managed reader") {
        const auto rows = map_space_tests::room_growth_rows();
        const auto fixed = [](const auto& row) {
            return row.native - row.header - grown_bytes(row.thing, static_cast<std::size_t>(row.count));
        };
        for (std::size_t i = 0; i < rows.size(); ++i) {
            const auto& row = rows[i];
            CAPTURE(row.thing);
            CAPTURE(row.count);
            CHECK(row.native <= row.managed);
            CHECK(fixed(row) == fixed(rows[i ^ 1U]));
            const map_space_tests::room_growth_scene grown(row.thing, row.count);
            auto scene = grown.scene();
            scene.limits.prepared_bytes = row.native;
            const auto whole = map::roof_evaluation_buffer::prepare(scene);
            REQUIRE(whole.buffer);
            CHECK(map::filled(whole.counts).header.bytes == row.header);
            scene.limits.prepared_bytes = row.native - 1;
            const auto below = map::roof_evaluation_buffer::prepare(scene);
            REQUIRE(below.capacity);
            CHECK(map::filled(below.capacity).limit == map::roof_capacity_limit::prepared_bytes);
            CHECK(map::filled(below.capacity).demand == row.native);
        }
    }

    TEST_CASE("a room takes the same bytes whether or not anyone asks for its refusal") {
        for (const auto* thing : {"touched", "raised", "posed", "faces", "bounds", "opened", "bands", "rings"}) {
            CAPTURE(thing);
            const map_space_tests::room_growth_scene grown(thing, 64);
            const auto scene = grown.scene();
            const auto prepares = [&](std::size_t bytes, map::membership_byte_refusal* refusal) {
                const map::membership_prepare_limits limits{262'144, bytes, refusal};
                return std::holds_alternative<map::membership_prepared_view>(
                    map::membership_prepared_view::build(scene.view, limits));
            };
            std::size_t refused = 0, accepted = std::size_t{1} << 26U;
            while (accepted - refused > 1) {
                const auto middle = refused + (accepted - refused) / 2;
                (prepares(middle, nullptr) ? accepted : refused) = middle;
            }
            map::membership_byte_refusal bytes;
            CHECK(prepares(accepted, &bytes));
            CHECK_FALSE(prepares(refused, &bytes));
            CHECK(bytes);
        }
    }
}
