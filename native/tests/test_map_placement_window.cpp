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
    std::optional<std::array<khaoz::worlddata::digest256, 2>> cell_stamps;
    const std::array<std::string_view, 1> tree{"tree"};
    const std::array clustered{map::placement_layer_routing{"props", tree, 0, true}};
    while (std::getline(input, line)) {
        const auto fields = trace::columns<9>(line, '\t');
        CAPTURE(fields[0]);
        CAPTURE(fields[1]);
        CAPTURE(fields[2]);
        const auto managed_peak = map_placement_trace::trace_number(fields[4]);
        const bool saturate = fields[2].ends_with("-budget");
        map::scene_acquisition_limits limits;
        limits.prepared_faces = static_cast<std::int32_t>(map_placement_trace::trace_number(fields[3]));
        limits.demand.prepared_bytes = static_cast<std::int64_t>(managed_peak);
        map::scene_acquisition_admission admission(limits);
        auto captured =
            map_placement_trace::capture_window(fields[0], fields[1] == "border", saturate ? nullptr : &admission);
        auto workspace = admission.begin();
        if (saturate)
            workspace.reserve(managed_peak);
        const bool cluster = fields[2].starts_with("cluster");
        const auto layers = cluster ? std::span<const map::placement_layer_routing>(clustered)
                                    : std::span<const map::placement_layer_routing>{};
        const auto animated = fields[2] == "cluster-animated-budget" ? std::span<const std::string_view>(tree)
                                                                     : std::span<const std::string_view>{};
        const auto result =
            map::prepare_placement_window(*captured.document, captured.window, {layers, animated}, &admission);
        CHECK(serialized(result) == fields[8]);
        const auto counts = admission.counts();
        CHECK(counts.peak_bytes <= managed_peak);
        CHECK(counts.patch_scopes == static_cast<std::int32_t>(map_placement_trace::trace_number(fields[5])));
        CHECK(counts.prepared_faces == map_placement_trace::trace_number(fields[6]));
        CHECK(counts.selected_resources == map_placement_trace::trace_number(fields[7]));
        CHECK(counts.transient_bytes == (saturate ? managed_peak : 0));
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
