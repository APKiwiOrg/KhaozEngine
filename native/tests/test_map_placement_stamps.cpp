#include "map_placement_trace_scene.hpp"
#include "worlddata/map/placement_render_rows.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <functional>
#include <limits>
#include <ostream>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace {

namespace map = khaoz::worlddata::map;

struct cell_inputs {
    map::cell_stamp_head head{{10, -2, 30}, .5F, "policy", 0};
    std::vector<map::cell_stamp_member> members{{"door",
                                                 "oak",
                                                 "aa",
                                                 .5F,
                                                 {11, -2, 31},
                                                 {1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 2, 3, 4, 1},
                                                 map::weld_placement{13, 1, 35, 1, .25F}},
                                                {"roof",
                                                 "fir",
                                                 "bb",
                                                 1,
                                                 {12, -1, 32},
                                                 {1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 5, 6, 7, 1},
                                                 map::weld_placement{17, 5, 39, 1, .5F}}};

    [[nodiscard]] map::drawn_stamp stamp() const {
        auto counted = head;
        counted.members = members.size();
        map::cell_stamp_writer writer(counted);
        for (const auto& member : members)
            writer.add(member);
        return writer.finish();
    }
};

struct change {
    std::string input;
    std::function<void(cell_inputs&)> edit;
};

/// One row for each input that the merged mesh of a cell depends on.
std::vector<change> cell_changes() {
    std::vector<change> rows{
        {"anchor x of the cell", [](cell_inputs& cell) { ++cell.head.anchor.x; }},
        {"anchor y of the cell", [](cell_inputs& cell) { ++cell.head.anchor.y; }},
        {"anchor z of the cell", [](cell_inputs& cell) { ++cell.head.anchor.z; }},
        {"weld cell size", [](cell_inputs& cell) { cell.head.weld_cell = .25F; }},
        {"digest of the routing policy", [](cell_inputs& cell) { cell.head.policy = "other"; }},
        {"id of a member", [](cell_inputs& cell) { cell.members[1].id = "shed"; }},
        {"asset of a member", [](cell_inputs& cell) { cell.members[1].asset = "elm"; }},
        {"sha256 of the last tier of a member", [](cell_inputs& cell) { cell.members[1].tier_sha256 = "bc"; }},
        {"units of a member", [](cell_inputs& cell) { cell.members[1].units_to_metres = 2; }},
        {"anchor x of a member", [](cell_inputs& cell) { ++cell.members[1].anchor.x; }},
        {"anchor y of a member", [](cell_inputs& cell) { ++cell.members[1].anchor.y; }},
        {"anchor z of a member", [](cell_inputs& cell) { ++cell.members[1].anchor.z; }},
        {"no weld of a member", [](cell_inputs& cell) { cell.members[1].weld.reset(); }},
        {"a member less", [](cell_inputs& cell) { cell.members.pop_back(); }},
        {"a member more", [](cell_inputs& cell) { cell.members.push_back(cell.members[1]); }}};
    constexpr std::array welds{&map::weld_placement::x, &map::weld_placement::y, &map::weld_placement::z,
                               &map::weld_placement::scale, &map::weld_placement::yaw};
    constexpr std::array<std::string_view, 5> names{"x", "y", "z", "scale", "yaw"};
    for (std::size_t at = 0; at < welds.size(); ++at)
        rows.push_back({std::string("weld ").append(names[at]), [field = welds[at]](cell_inputs& cell) {
                            auto weld = cell.members[1].weld.value_or(map::weld_placement{});
                            weld.*field += 1;
                            cell.members[1].weld = weld;
                        }});
    for (std::size_t at = 0; at < 16; ++at)
        rows.push_back({std::string("matrix ").append(std::to_string(at)),
                        [at](cell_inputs& cell) { cell.members[1].matrix[at] += 1; }});
    return rows;
}

bool starts_with_maker(const map::drawn_stamp& stamp) {
    const auto mark = std::as_bytes(std::span(map::drawn_stamp::maker));
    return std::ranges::equal(std::span(stamp.value).first(mark.size()), mark);
}

} // namespace

TEST_CASE("the stamp of a cell changes with each of its inputs" * doctest::test_suite("map_placement_stamps")) {
    const cell_inputs cell;
    std::vector<map::drawn_stamp> seen{cell.stamp()};
    CHECK(cell.stamp() == seen.front());
    for (const auto& row : cell_changes()) {
        CAPTURE(row.input);
        auto changed = cell;
        row.edit(changed);
        const auto stamp = changed.stamp();
        CHECK(std::ranges::find(seen, stamp) == seen.end());
        seen.push_back(stamp);
    }
}

TEST_CASE("two texts beside each other never share a stamp" * doctest::test_suite("map_placement_stamps")) {
    cell_inputs first, second;
    first.members[0].id = "ab";
    first.members[0].asset = "c";
    second.members[0].id = "a";
    second.members[0].asset = "bc";
    CHECK(first.stamp() != second.stamp());
    second = first;
    first.head.policy = "";
    second.head.policy = std::string_view("\0", 1);
    CHECK(first.stamp() != second.stamp());
}

TEST_CASE("a stamp takes the bits of each number as they are" * doctest::test_suite("map_placement_stamps")) {
    // No row has an infinity or NaN, since a pose must fit float32. Should one come, each still has a stamp of its own.
    // Minus zero differs from zero, as in the managed digests.
    constexpr auto infinity = std::numeric_limits<float>::infinity();
    constexpr auto nan = std::numeric_limits<float>::quiet_NaN();
    std::vector<map::drawn_stamp> seen;
    for (const auto value : {0.0F, -0.0F, infinity, -infinity, nan}) {
        CAPTURE(value);
        cell_inputs cell;
        cell.members[1].matrix[1] = value;
        CHECK(cell.stamp() == cell.stamp());
        CHECK(std::ranges::find(seen, cell.stamp()) == seen.end());
        seen.push_back(cell.stamp());
    }
}

TEST_CASE("the outline of a roof follows its cell and its member" * doctest::test_suite("map_placement_stamps")) {
    cell_inputs cell;
    const auto stamp = cell.stamp();
    const auto outline = map::roof_outline_stamp(stamp, "roof");
    CHECK(outline == map::roof_outline_stamp(stamp, "roof"));
    CHECK(outline != stamp);
    CHECK(outline != map::roof_outline_stamp(stamp, "door"));
    ++cell.head.anchor.x;
    CHECK(outline != map::roof_outline_stamp(cell.stamp(), "roof"));
}

TEST_CASE("the stamp of a row changes with each of its inputs and names its maker" *
          doctest::test_suite("map_placement_stamps")) {
    const auto window =
        map_placement_trace::capture("fixtures/map/maps/rooms/whole.json", map_placement_trace::full_window(), "rooms");
    const auto& scene = *window.window.scene;
    const auto& graph = scene.generation().assets().graph();
    const auto& placement = scene.product().seating().placements.front();
    const auto made = map::make_placement_row(
        graph, {placement, map::placement_pose(scene.product().transforms(), placement), {}, {}, true});
    REQUIRE(std::holds_alternative<map::placement_render_row>(made));
    const auto& sample = std::get<map::placement_render_row>(made);
    const auto* descriptor = graph.find_asset(sample.asset);
    REQUIRE(descriptor != nullptr);
    std::string_view alternative_resource;
    for (std::size_t i = 0; i < graph.resource_count(); ++i) {
        const auto& reference = graph.resource_at(i).declaration().reference;
        if (reference.id != descriptor->mesh_resource_id) {
            alternative_resource = reference.id;
            break;
        }
    }
    REQUIRE_FALSE(alternative_resource.empty());
    auto asset = *descriptor;
    asset.lod_resource_ids = {asset.mesh_resource_id};
    asset.material_resource_ids = {asset.mesh_resource_id};
    auto row = sample;
    row.number = 7;
    row.cell = map::placement_cell_key{"layer", 1, 2, 3, 4};
    const auto stamp = map::placement_row_stamp(graph, asset, row);
    const auto changed = [&](std::string_view field, auto edit) {
        CAPTURE(field);
        auto changed_row = row;
        auto changed_asset = asset;
        edit(changed_row, changed_asset);
        CHECK(map::placement_row_stamp(graph, changed_asset, changed_row) != stamp);
    };
    changed("ID", [](auto& value, auto&) { value.id = "changed"; });
    changed("asset", [](auto& value, auto&) { value.asset = "changed"; });
    changed("roof", [](auto& value, auto&) { value.roof = !value.roof; });
    changed("number", [](auto& value, auto&) { value.number = 8; });
    changed("no number", [](auto& value, auto&) { value.number.reset(); });
    changed("no cell", [](auto& value, auto&) { value.cell.reset(); });
    for (const auto axis : {&map::submission_anchor::x, &map::submission_anchor::y, &map::submission_anchor::z})
        changed("anchor axis", [&](auto& value, auto&) { ++(value.geometry.anchor.*axis); });
    for (std::size_t i = 0; i < row.geometry.matrix.size(); ++i) {
        CAPTURE(i);
        changed("matrix element", [&](auto& value, auto&) { value.geometry.matrix[i] += 1.0F; });
    }
    changed("cell layer", [](auto& value, auto&) {
        if (value.cell)
            value.cell->layer = "changed";
    });
    for (const auto key : {&map::placement_cell_key::x, &map::placement_cell_key::z, &map::placement_cell_key::plane,
                           &map::placement_cell_key::cohort})
        changed("cell coordinate", [&](auto& value, auto&) {
            if (value.cell)
                ++((*value.cell).*key);
        });
    for (const auto bound : {&map::scene_box::min_x, &map::scene_box::min_y, &map::scene_box::min_z,
                             &map::scene_box::max_x, &map::scene_box::max_y, &map::scene_box::max_z})
        changed("bound", [&](auto& value, auto&) { value.geometry.bounds.*bound += 1.0; });
    changed("source unit", [](auto&, auto& value) { value.source_units_to_metres += 1.0F; });
    changed("mesh resource", [&](auto&, auto& value) { value.mesh_resource_id = alternative_resource; });
    changed("LOD resource", [&](auto&, auto& value) { value.lod_resource_ids.front() = alternative_resource; });
    changed("material resource",
            [&](auto&, auto& value) { value.material_resource_ids.front() = alternative_resource; });
    changed("LOD count", [](auto&, auto& value) { value.lod_resource_ids.clear(); });
    changed("material count", [](auto&, auto& value) { value.material_resource_ids.clear(); });

    for (const auto& each : {stamp, cell_inputs{}.stamp(), map::roof_outline_stamp(stamp, "roof")})
        CHECK(starts_with_maker(each));
    // A managed digest is the text of hexadecimal digits, so it never starts like this.
    CHECK(map::drawn_stamp::maker.find_first_not_of("0123456789abcdefABCDEF") != std::string_view::npos);
}
