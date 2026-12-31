#include "map_placement_trace_scene.hpp"
#include "worlddata/map/filled.hpp"
#include "worlddata/map/root_surfaces.hpp"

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
#include <utility>
#include <variant>

namespace {

namespace map = khaoz::worlddata::map;
namespace trace = map_prefab_inventory_trace;

std::string refused(const map::window_failure& failure) {
    constexpr std::array<std::string_view, 6> steps{"scene",      "plant_inputs", "placement_cells",
                                                    "placements", "plant_rows",   "window_roofs"};
    // The managed preparation has one answer for the last three.
    constexpr std::array<std::string_view, 12> states{
        "CompleteForScope", "Incomplete", "Missing",     "Corrupt", "Stale",   "CapacityExceeded",
        "NotRepresentable", "Invalid",    "OutOfMemory", "Invalid", "Invalid", "Invalid"};
    std::ostringstream text;
    text << steps.at(static_cast<std::size_t>(failure.step)) << '\t'
         << states.at(static_cast<std::size_t>(failure.status)) << '\t';
    if (failure.capacity) {
        const auto& detail = *failure.capacity;
        text << detail.budget().view() << ',' << detail.actual_count() << ',' << detail.limit();
    } else {
        text << '-';
    }
    text << "\t-\t-\t-\t-\t-\t";
    if (failure.detail && failure.detail->reason == map::refusal_reason::identity_duplicate)
        text << failure.detail->owner_id().view();
    else if (failure.detail && failure.detail->reason == map::refusal_reason::asset_descriptor_mismatch)
        text << failure.detail->asset_id().view();
    else if (failure.detail && !failure.detail->layer_id().view().empty() && !failure.detail->asset_id().view().empty())
        text << failure.detail->layer_id().view() << ',' << failure.detail->asset_id().view();
    else
        text << '-';
    text << "\t-\t-\t-\t-\t-\t-\t-";
    return text.str();
}

std::string planted(const map::window_plant_rows* plants) {
    std::string text;
    if (plants != nullptr)
        for (const auto& chunk : plants->chunks) {
            // Only a chunk off the raster prepares nothing. The managed window leaves it out.
            if (chunk->work.prepare_scopes == 0)
                continue;
            if (!text.empty())
                text.push_back(',');
            text.append(plants->layers[chunk->key.layer]).append("/").append(std::to_string(chunk->key.chunk.x));
            text.append("/").append(std::to_string(chunk->key.chunk.z)).append(":");
            text.append(std::to_string(chunk->columns.xs.size())).append(":").append(chunk->digest, 0, 16);
        }
    return text.empty() ? "-" : text;
}

template <typename Rows, typename Write> void joined(std::ostream& text, const Rows& rows, char mark, Write write) {
    if (rows.empty())
        text << '-';
    for (const auto& row : rows) {
        if (&row != &rows.front())
            text << mark;
        write(row);
    }
}

void add_details(std::ostream& text, const map::window_placement_rows& product) {
    joined(text, product.rows, ',', [&](const map::placement_render_row& row) {
        if (row.layer)
            text << *row.layer;
        else
            text << '-';
    });
    text << '\t';
    joined(text, product.cells, ';', [&](const map::window_placement_cell& cell) {
        joined(text, cell.welds, '/', [&](const map::weld_placement& at) {
            text << std::bit_cast<std::uint32_t>(at.x) << ',' << std::bit_cast<std::uint32_t>(at.y) << ','
                 << std::bit_cast<std::uint32_t>(at.z) << ',' << std::bit_cast<std::uint32_t>(at.scale) << ','
                 << std::bit_cast<std::uint32_t>(at.yaw);
        });
    });
    text << '\t';
    joined(text, product.cells, ';', [&](const map::window_placement_cell& cell) {
        const auto& box = cell.bounds;
        const std::array corners{box.min_x, box.min_y, box.min_z, box.max_x, box.max_y, box.max_z};
        joined(text, corners, ',', [&](const double& value) { text << std::bit_cast<std::uint64_t>(value); });
    });
    text << '\t';
    constexpr std::array<std::string_view, 3> names{"Ordinary", "Cluster", "Animated"};
    joined(text, product.routes, ',',
           [&](const map::placement_route& route) { text << names.at(static_cast<std::size_t>(route)); });
}

void add_groups(std::ostream& text, const map::window_plant_rows* plants) {
    bool first = true;
    if (plants != nullptr)
        for (const auto& chunk : plants->chunks) {
            if (!chunk->summary)
                continue;
            if (!std::exchange(first, false))
                text << ';';
            const auto& [anchor, box, ranges, digest] = *chunk->summary;
            const bool placed = !chunk->placement.empty();
            text << (placed ? chunk->placement
                            : map::plant_chunk_name(plants->layers[chunk->key.layer], chunk->key.chunk))
                 << ':' << std::string_view(digest).substr(0, 16) << ':';
            const std::array corners{box.min_x, box.min_y, box.min_z, box.max_x, box.max_y, box.max_z};
            joined(text, corners, ',', [&](const double& value) { text << std::bit_cast<std::uint64_t>(value); });
            const auto& view = chunk->view;
            CHECK(view.anchor == std::array{anchor.x, anchor.y, anchor.z});
            CHECK((view.space == khaoz::worlddata::plant_space::anchor_local) == placed);
            if (placed) {
                const auto& place = view.transforms[0].rows[3];
                REQUIRE(ranges.size() == 1);
                CHECK(std::array{ranges[0].min_x, ranges[0].min_z, ranges[0].max_x, ranges[0].max_z} ==
                      std::array{place[0], place[2], place[0], place[2]});
            }
        }
    if (first)
        text << '-';
}

std::string serialized(const map::window_placement_rows& product, const map::window_plant_rows* plants) {
    std::ostringstream text;
    text << "-\tCompleteForScope\t-\t";
    const auto rows = std::span(product.rows);
    bool first_cell = true;
    for (const auto& cell : product.cells) {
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
    if (product.cells.empty())
        text << '-';
    for (const auto& cell : product.cells) {
        if (&cell != product.cells.data())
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
    text << "\t-\t" << planted(plants) << '\t';
    add_details(text, product);
    text << '\t';
    add_groups(text, plants);
    text << '\t';
    joined(text, product.rows, ',', [&](const map::placement_render_row& row) {
        const auto bits = map_placement_trace::geometry_text(row.geometry);
        text << map::hex_text(khaoz::worlddata::sha256(std::as_bytes(std::span(bits)))).substr(0, 16);
    });
    return text.str();
}

} // namespace

TEST_CASE("the stamp of a cell covers the rows, the last tier, the weld and the policy of its window" *
          doctest::test_suite("map_placement_window_seeds")) {
    const auto source = map_placement_trace::open_window("shore", false);
    const auto& graph = source.generation->assets().graph();
    std::size_t outlines = 0;
    for (const std::string_view policy : {"cluster", "cluster-welded"}) {
        CAPTURE(policy);
        auto routing = map_placement_trace::routing(policy);
        routing.digest = "near";
        map::window_placements placements(routing);
        const std::array<map::window_product*, 1> products{&placements};
        map::window_preparation window(*source.document, source.generation, source.scope, {}, products);
        REQUIRE(map_placement_trace::finish(window) == map::window_state::whole);
        const auto& product = *placements.rows();
        REQUIRE(product.cells.size() == 2);
        for (const auto& cell : product.cells) {
            map::cell_stamp_writer writer({cell.domain.anchor, routing.layers.front().weld_cell, "near", cell.count});
            for (std::size_t at = 0; at < cell.count; ++at) {
                const auto& row = product.rows[cell.first + at];
                const auto& asset = *graph.find_asset(row.asset);
                REQUIRE_FALSE(asset.lod_resource_ids.empty());
                const auto& tier = *graph.find_resource(asset.lod_resource_ids.back());
                writer.add({row.id, row.asset, tier.declaration().reference.sha256, asset.source_units_to_metres,
                            row.geometry.anchor, row.geometry.matrix,
                            policy == "cluster-welded" ? std::optional(cell.welds.at(at)) : std::nullopt});
            }
            CHECK(cell.stamp == writer.finish());
            REQUIRE(cell.outlines.size() == (cell.key.cohort == 1 ? cell.count : 0));
            for (std::size_t at = 0; at < cell.outlines.size(); ++at, ++outlines)
                CHECK(cell.outlines[at] == map::roof_outline_stamp(cell.stamp, product.rows[cell.first + at].id));
        }
    }
    CHECK(outlines == 2);
}

TEST_CASE("the window publishes the managed cell membership, row order and first refusal" *
          doctest::test_suite("map_placement_window_seeds")) {
    std::ifstream input("fixtures/map/placement-cell-windows.tsv");
    std::string line;
    REQUIRE(std::getline(input, line));
    std::size_t count = 0;
    std::size_t overlapping_windows = 0;
    std::optional<std::array<map::drawn_stamp, 2>> cell_stamps;
    std::optional<std::array<map::drawn_stamp, 2>> two_layer_stamps;
    std::optional<map::drawn_stamp> roof_door;
    while (std::getline(input, line)) {
        const auto fields = trace::columns<24>(line, '\t');
        CAPTURE(fields[0]);
        CAPTURE(fields[1]);
        CAPTURE(fields[2]);
        CAPTURE(fields[3]);
        const auto source = map_placement_trace::open_window(fields[0], fields[1] == "border", fields[2]);
        int reads = 0;
        source.document->observe_file({&reads, [](void* count) { ++*static_cast<int*>(count); }});
        const map_placement_trace::window_choice choice(fields, *source.generation);
        map::window_preparation window(*source.document, source.generation, source.scope, choice.limits,
                                       choice.products);
        const auto state = map_placement_trace::finish(window);
        const auto* product = choice.placements->rows();
        CHECK((product != nullptr) == (state == map::window_state::whole));
        if (product == nullptr) {
            CHECK(choice.plants->rows() == nullptr);
            CHECK(map_placement_trace::held(window) == 0);
        }
        const auto answer =
            product ? serialized(*product, choice.plants->rows()) : refused(map::filled(window.failure()));
        CHECK(answer == line.substr(static_cast<std::size_t>(fields[8].data() - line.data())));
        // However many acquisitions a window makes. A map of one file has no manifest to compare.
        const bool pinned = source.document->lease().picture().form == map::root_form::manifest;
        if (product != nullptr)
            CHECK(reads == (pinned ? 2 : 0));
        const auto counts = window.admitted();
        CHECK(counts.peak_bytes <= map_placement_trace::trace_number(fields[4]));
        CHECK(counts.patch_scopes == static_cast<std::int32_t>(map_placement_trace::trace_number(fields[5])));
        CHECK(counts.prepared_faces == map_placement_trace::trace_number(fields[6]));
        CHECK(counts.selected_resources == map_placement_trace::trace_number(fields[7]));
        if (fields[0] == "shore" && fields[2] == "cluster") {
            REQUIRE(product != nullptr);
            REQUIRE(product->cells.size() == 2);
            const std::array stamps{product->cells[0].stamp, product->cells[1].stamp};
            if (cell_stamps)
                CHECK(*cell_stamps == stamps);
            else
                cell_stamps = stamps;
            ++overlapping_windows;
        }
        if (fields[0] == "shore-union" && !fields[2].ends_with("+plants")) {
            REQUIRE(product != nullptr);
            const auto& rows = product->rows;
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
            REQUIRE(product != nullptr);
            REQUIRE(product->cells.size() == 2);
            const std::array stamps{product->cells[0].stamp, product->cells[1].stamp};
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
    CHECK(count == 87);
}
