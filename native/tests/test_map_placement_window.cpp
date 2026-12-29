#include "map_placement_trace_scene.hpp"
#include "worlddata/map/placement_window.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstdint>
#include <fstream>
#include <optional>
#include <ostream>
#include <sstream>
#include <string>
#include <string_view>
#include <variant>

namespace {

namespace map = khaoz::worlddata::map;
namespace trace = map_prefab_inventory_trace;

map_placement_trace::captured_scene window(std::string_view name, bool border) {
    const bool roof_union = name == "shore-union";
    auto opened = roof_union
                      ? map::open_map::from_file("fixtures/map/placement-cell-roof-union.json")
                      : map::open_map::from_folder(std::string("fixtures/map/maps/").append(name).append("/tiled"));
    REQUIRE(std::holds_alternative<std::unique_ptr<map::open_map>>(opened));
    auto document = std::get<std::unique_ptr<map::open_map>>(std::move(opened));
    auto assets = map::verify_assets(trace::source(*document->lease().picture().root, roof_union ? "shore" : name));
    REQUIRE(std::holds_alternative<std::shared_ptr<const map::verified_assets>>(assets));
    auto captured = map::scene_generation::capture(
        *document, std::get<std::shared_ptr<const map::verified_assets>>(std::move(assets)));
    REQUIRE(std::holds_alternative<std::shared_ptr<const map::scene_generation>>(captured));
    auto scope = map_placement_trace::full_window();
    if (border) {
        scope.draw = name == "cave" ? map::scene_box{2, -64, 2.5, 6, 32, 3.5} : map::scene_box{-1, -64, -1, 2, 32, 2};
        scope.surfaces.minimum = {static_cast<float>(scope.draw.min_x), static_cast<float>(scope.draw.min_z)};
        scope.surfaces.maximum = {static_cast<float>(scope.draw.max_x), static_cast<float>(scope.draw.max_z)};
    }
    auto selected = map::acquire_scene(
        *document, std::get<std::shared_ptr<const map::scene_generation>>(std::move(captured)), scope);
    REQUIRE(selected.scene);
    return {std::move(document), std::move(selected)};
}

std::string serialized(const map::placement_window_result& result) {
    constexpr std::array<std::string_view, 10> states{
        "CompleteForScope", "WholeWorldComplete", "Incomplete", "Missing",    "Corrupt", "Stale",
        "CapacityExceeded", "NotRepresentable",   "Invalid",    "OutOfMemory"};
    std::ostringstream text;
    text << states.at(static_cast<std::size_t>(result.status)) << '\t';
    if (!result.product) {
        if (result.capacity) {
            const auto& detail = *result.capacity;
            text << detail.budget().view() << ',' << detail.actual_count() << ',' << detail.limit();
        } else {
            text << '-';
        }
        text << "\t-\t-\t-";
        return text.str();
    }
    text << "-\t";
    const auto rows = std::span(result.product->rows);
    bool first_cell = true;
    for (const auto& cell : result.product->cells) {
        if (!first_cell)
            text << ';';
        first_cell = false;
        const auto& key = cell.key;
        text << key.layer << '/' << key.x << '/' << key.z << '/' << key.plane << '/' << key.cohort << ':';
        bool first_member = true;
        for (const auto& row : rows.subspan(cell.first, cell.count)) {
            if (!first_member)
                text << ',';
            first_member = false;
            text << row.id;
        }
    }
    if (first_cell)
        text << '-';
    text << '\t';
    bool first_row = true;
    for (const auto& row : rows) {
        if (!first_row)
            text << ',';
        first_row = false;
        text << row.id;
    }
    if (first_row)
        text << '-';
    text << '\t';
    bool first_roof = true;
    for (const auto& row : rows) {
        if (!row.roof)
            continue;
        if (!first_roof)
            text << ',';
        first_roof = false;
        text << row.id;
    }
    if (first_roof)
        text << '-';
    return text.str();
}

} // namespace

TEST_CASE("the window publishes the managed cell membership, row order and first refusal" *
          doctest::test_suite("map_placement_window_seeds")) {
    std::ifstream input("fixtures/map/placement-cell-windows.tsv");
    std::string line;
    REQUIRE(std::getline(input, line));
    std::size_t count = 0;
    std::size_t overlapping_windows = 0;
    std::optional<std::array<std::string, 2>> cell_stamps;
    const std::array<std::string_view, 1> tree{"tree"};
    const std::array clustered{map::placement_layer_routing{"props", tree, 0, true}};
    map_placement_trace::captured_scene captured;
    std::string captured_name;
    bool captured_border = false;
    while (std::getline(input, line)) {
        const auto fields = trace::columns<4>(line, '\t');
        CAPTURE(fields[0]);
        CAPTURE(fields[1]);
        CAPTURE(fields[2]);
        const bool border = fields[1] == "border";
        if (captured_name != fields[0] || captured_border != border) {
            captured = window(fields[0], border);
            captured_name = fields[0];
            captured_border = border;
        }
        const bool cluster = fields[2].starts_with("cluster");
        const auto layers = cluster ? std::span<const map::placement_layer_routing>(clustered)
                                    : std::span<const map::placement_layer_routing>{};
        map::placement_scene_usage usage{};
        if (fields[2] == "cluster-budget")
            usage.retained_bytes = static_cast<std::uint64_t>(captured.window.scene->limits().demand.prepared_bytes);
        const auto result = map::prepare_placement_window(*captured.document, captured.window, {layers, {}}, usage);
        CHECK(serialized(result) == fields[3]);
        if (fields[0] == "shore" && fields[2] == "cluster") {
            REQUIRE(result.product);
            REQUIRE(result.product->cells.size() == 2);
            const std::array stamps{result.product->cells[0].stamp, result.product->cells[1].stamp};
            if (cell_stamps)
                CHECK(*cell_stamps == stamps);
            else
                cell_stamps = stamps;
            ++overlapping_windows;
        }
        ++count;
    }
    CHECK(overlapping_windows > 1);
    CHECK(count > 0);
}
