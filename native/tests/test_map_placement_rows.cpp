#include "map_placement_trace_scene.hpp"
#include "worlddata/map/placement_render_rows.hpp"
#include "worlddata/map/placement_roofs.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <bit>
#include <charconv>
#include <cstdint>
#include <fstream>
#include <map>
#include <ostream>
#include <sstream>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace {

namespace map = khaoz::worlddata::map;
namespace trace = map_prefab_inventory_trace;

class scenes {
  public:
    const map::scene_acquisition_result& at(std::string_view name) {
        auto found = maps_.find(name);
        if (found == maps_.end()) {
            const auto path = std::string("fixtures/map/maps/").append(name).append("/whole.json");
            auto captured = map_placement_trace::capture(path, map_placement_trace::full_window(), name);
            found = maps_.emplace(name, std::move(captured)).first;
        }
        return found->second.window;
    }

  private:
    std::map<std::string, map_placement_trace::captured_scene, map::ordinal_less> maps_;
};

double from_bits(std::string_view field) {
    std::uint64_t value{};
    const auto parsed = std::from_chars(field.data(), field.data() + field.size(), value);
    REQUIRE(parsed.ptr == field.data() + field.size());
    REQUIRE(parsed.ec == std::errc{});
    return std::bit_cast<double>(value);
}

map::effective_transform input(std::string_view field) {
    const auto values = trace::columns<5>(field, ',');
    return {from_bits(values[0]), from_bits(values[1]), from_bits(values[2]), from_bits(values[3]),
            from_bits(values[4])};
}

std::string numbers(const map::placement_render_geometry& result) {
    std::ostringstream row;
    row << result.anchor.x << ',' << result.anchor.y << ',' << result.anchor.z;
    for (float value : result.matrix)
        row << ',' << std::bit_cast<std::uint32_t>(value);
    const auto& b = result.bounds;
    for (double value : {b.min_x, b.min_y, b.min_z, b.max_x, b.max_y, b.max_z})
        row << ',' << std::bit_cast<std::uint64_t>(value);
    return row.str();
}

std::string placement_geometry(const map::scoped_scene& scene, std::span<const std::string_view, 5> fields) {
    auto pose = input(fields[3]);
    if (fields[1] != "-") {
        const auto& placements = scene.product().seating().placements;
        const auto found = std::ranges::find(placements, fields[1], &map::effective_resolved_placement::id);
        REQUIRE(found != placements.end());
        const auto poses = scene.product().transforms();
        pose = map::placement_pose(poses, *found);
        const auto expected = input(fields[3]);
        CHECK(std::bit_cast<std::uint64_t>(pose.x) == std::bit_cast<std::uint64_t>(expected.x));
        CHECK(std::bit_cast<std::uint64_t>(pose.y) == std::bit_cast<std::uint64_t>(expected.y));
        CHECK(std::bit_cast<std::uint64_t>(pose.z) == std::bit_cast<std::uint64_t>(expected.z));
        CHECK(std::bit_cast<std::uint64_t>(pose.yaw_radians) == std::bit_cast<std::uint64_t>(expected.yaw_radians));
        CHECK(std::bit_cast<std::uint64_t>(pose.scale) == std::bit_cast<std::uint64_t>(expected.scale));
    }
    const auto* asset = scene.generation().assets().graph().find_asset(fields[2]);
    REQUIRE(asset);
    const auto result = map::make_placement_geometry(*asset, pose);
    if (const auto* refusal = std::get_if<map::refusal>(&result)) {
        REQUIRE(refusal->reason == map::refusal_reason::geometry_not_representable);
        if (refusal->has(map::refusal_field::field_path))
            return std::string("GeometryNotRepresentable,").append(refusal->field_path().view());
        return "NotRepresentable";
    }
    return numbers(std::get<map::placement_render_geometry>(result));
}

void check_stamped_fields(const map::asset_graph& graph, const map::placement_render_row& sample) {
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

    asset.source_units_to_metres = 1;
    asset.render_bounds = {{0, 0, 0}, {1, 1, 1}};
    asset.lod_bounds = map::asset_bounds{{0, 0, 0}, {1, 3, 1}};
    asset.light_bounds.reset();
    const auto geometry = map::make_placement_geometry(asset, {0, 0, 0, 0, 1});
    const auto* result = std::get_if<map::placement_render_geometry>(&geometry);
    REQUIRE(result != nullptr);
    CHECK(result->bounds.max_y >= 3.0);
}

} // namespace

TEST_CASE("placement anchors, finished matrices and bounds match managed numeric bits" *
          doctest::test_suite("map_placement_rows")) {
    std::ifstream file("fixtures/map/placement-cell-transforms.tsv");
    std::string line;
    REQUIRE(std::getline(file, line));
    scenes acquired;
    std::size_t count = 0;
    while (std::getline(file, line)) {
        const auto fields = trace::columns<5>(line, '\t');
        CAPTURE(fields[0]);
        CAPTURE(fields[1]);
        CHECK(placement_geometry(*acquired.at(fields[0]).scene, fields) == fields[4]);
        ++count;
    }
    CHECK(count > 0);
}

TEST_CASE("placement content retains the managed cluster stamp and its own roof row identity" *
          doctest::test_suite("map_placement_rows")) {
    std::ifstream file("fixtures/map/placement-cell-stamps.tsv");
    std::string line;
    REQUIRE(std::getline(file, line));
    scenes acquired;
    std::size_t count = 0;
    while (std::getline(file, line)) {
        const auto fields = trace::columns<3>(line, '\t');
        CAPTURE(fields[0]);
        const auto& window = acquired.at(fields[0]);
        const auto& scene = *window.scene;
        const auto& placements = scene.product().seating().placements;
        const auto& graph = scene.generation().assets().graph();
        const auto frames = scene.product().transforms();
        auto prepared = map::prepare_placement_roofs(window, {}, false);
        REQUIRE(std::holds_alternative<map::placement_roof_product>(prepared));
        const auto& roof = std::get<map::placement_roof_product>(prepared);
        map::roof_evaluation_scratch scratch(roof.evaluation);
        const auto evaluated = roof.evaluation.evaluate({{}, 0.0F, 0.0F, 0.0F}, map::roof_mode::always_hidden, scratch);
        std::vector<map::placement_render_row> rows;
        std::istringstream members{std::string(fields[1])};
        for (std::string id; std::getline(members, id, ',');) {
            const auto found = std::ranges::find(placements, id, &map::effective_resolved_placement::id);
            REQUIRE(found != placements.end());
            const auto slot = roof.index(id);
            const auto index = slot.value_or(evaluated.rows.size());
            REQUIRE(index < evaluated.rows.size());
            const auto& visibility = evaluated.rows[index];
            CHECK(visibility.roof == id);
            CHECK_FALSE(visibility.colour_visible);
            CHECK(visibility.cast_shadows);
            CHECK_FALSE(visibility.camera_boom_blocks);
            CHECK(visibility.sky_picking_blocks);
            const auto pose = map::placement_pose(frames, *found);
            auto row = map::make_placement_row(graph, {*found, pose, {}, slot, true});
            const auto alternate = map::make_placement_row(graph, {*found, pose, {}, index + 1, true});
            const auto ordinary = map::make_placement_row(graph, {*found, pose, {}, slot, false});
            auto translated = pose;
            translated.x += .25;
            const auto moved = map::make_placement_row(graph, {*found, translated, {}, slot, true});
            REQUIRE(std::holds_alternative<map::placement_render_row>(row));
            REQUIRE(std::holds_alternative<map::placement_render_row>(alternate));
            REQUIRE(std::holds_alternative<map::placement_render_row>(moved));
            const auto& stamp = std::get<map::placement_render_row>(row).stamp;
            CHECK(stamp == std::get<map::placement_render_row>(alternate).stamp);
            CHECK(stamp != std::get<map::placement_render_row>(moved).stamp);
            REQUIRE(std::holds_alternative<map::placement_render_row>(ordinary));
            CHECK(stamp != std::get<map::placement_render_row>(ordinary).stamp);
            rows.push_back(std::get<map::placement_render_row>(std::move(row)));
        }
        REQUIRE_FALSE(rows.empty());
        CHECK(map::managed_cluster_stamp(graph.hash(), rows) == fields[2]);
        check_stamped_fields(graph, rows.front());
        ++count;
    }
    CHECK(count > 0);
}
