#include "map_placement_trace_scene.hpp"
#include "worlddata/map/filled.hpp"
#include "worlddata/map/placement_window.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bit>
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
        text << "\t-\t-\t-\t-\t-\t";
        if (result.detail && !result.detail->layer_id().view().empty() && !result.detail->asset_id().view().empty())
            text << result.detail->layer_id().view() << ',' << result.detail->asset_id().view();
        else
            text << '-';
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
    text << '\t';
    if (result.product->cells.empty())
        text << '-';
    for (const auto& cell : result.product->cells) {
        if (&cell != result.product->cells.data())
            text << ';';
        const auto& domain = cell.domain;
        text << domain.anchor.x << ',' << domain.anchor.y << ',' << domain.anchor.z << ','
             << std::bit_cast<std::uint32_t>(domain.minimum.x) << ',' << std::bit_cast<std::uint32_t>(domain.minimum.z)
             << ',' << std::bit_cast<std::uint32_t>(domain.maximum.x) << ','
             << std::bit_cast<std::uint32_t>(domain.maximum.z);
    }
    text << '\t';
    if (rows.empty())
        text << '-';
    for (const auto& row : rows) {
        if (&row != rows.data())
            text << ',';
        if (row.roof_index)
            text << *row.roof_index;
        else
            text << '-';
    }
    text << "\t-";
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
    std::optional<std::array<khaoz::worlddata::digest256, 2>> two_layer_stamps;
    std::optional<khaoz::worlddata::digest256> roof_door;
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
        const auto result = map::prepare_placement_window(*captured.document, captured.window,
                                                          map_placement_trace::routing(fields[2]), &admission);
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
        if (fields[0] == "shore-union") {
            REQUIRE(result.product);
            const auto& rows = result.product->rows;
            const auto door = std::ranges::find(rows, "door", &map::placement_render_row::id);
            REQUIRE(door != rows.end());
            CHECK_FALSE(door->roof_index);
            if (fields[2] == "cluster") {
                CHECK(door->roof);
                roof_door = door->stamp;
            } else {
                REQUIRE(roof_door);
                CHECK_FALSE(door->roof);
                CHECK(door->stamp != map::filled(roof_door));
            }
        }
        if (fields[2] == "cluster-two") {
            REQUIRE(result.product);
            REQUIRE(result.product->cells.size() == 2);
            const std::array stamps{result.product->cells[0].stamp, result.product->cells[1].stamp};
            if (fields[0] == "shore-two-layers")
                two_layer_stamps = stamps;
            else {
                REQUIRE(two_layer_stamps);
                const auto& previous = map::filled(two_layer_stamps);
                CHECK(previous[0] == stamps[0]);
                CHECK(previous[1] != stamps[1]);
            }
        }
        ++count;
    }
    CHECK(overlapping_windows > 1);
    CHECK(count == 19);
}
