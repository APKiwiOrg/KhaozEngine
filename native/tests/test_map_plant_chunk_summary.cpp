#include "map_prefab_inventory_trace.hpp"
#include "map_session_folder.hpp"
#include "worlddata/map/placed_plants.hpp"

#include <doctest/doctest.h>

#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <ostream>
#include <string>
#include <string_view>
#include <vector>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::map;
using map_prefab_inventory_trace::unhex;
using map_session::number_of;

template <std::size_t Size> std::array<float, Size> singles(std::string_view text) {
    const auto cells = map_session::split(text, ',');
    REQUIRE(cells.size() == Size);
    std::array<float, Size> values{};
    for (std::size_t i = 0; i < Size; ++i)
        values[i] = std::bit_cast<float>(number_of<std::int32_t>(cells[i]));
    return values;
}

struct traced_chunk {
    std::string layer;
    foliage::coord key{};
    std::vector<std::string> ids;
    std::vector<std::array<float, 8>> boxes;
    plant_columns columns;

    void add_row(const std::string& model, const std::array<float, 20>& v) {
        std::size_t index = 0;
        while (index < columns.models.size() && columns.models[index] != model)
            ++index;
        if (index == columns.models.size())
            columns.models.push_back(model);
        columns.model_indices.push_back(static_cast<std::int32_t>(index));
        columns.ranks.push_back(v[0]);
        columns.positions.push_back({v[1], v[2], v[3]});
        tiles::world_matrix transform{};
        for (std::size_t i = 0; i < 16; ++i)
            transform.rows[i / 4][i % 4] = v[4 + i];
        columns.transforms.push_back(transform);
    }

    [[nodiscard]] plant_chunk_summary_result summarize(bool fused) const {
        std::vector<plant_model_extent> extents;
        for (std::size_t i = 0; i < ids.size(); ++i) {
            const auto& v = boxes[i];
            extents.push_back({ids[i], {v[0], v[1], v[2]}, {v[3], v[4], v[5]}, v[6], v[7]});
        }
        khaoz::fp::runtime_math math{};
        math.fused_steps = fused;
        return summarize_plant_chunk(columns, layer, key, extents, math);
    }
};

std::string anchor_text(const plant_anchor& anchor) {
    return std::to_string(anchor.x) + "," + std::to_string(anchor.y) + "," + std::to_string(anchor.z);
}

std::string bounds_text(const plant_box& box) {
    std::string result;
    for (const auto value : {box.min_x, box.min_y, box.min_z, box.max_x, box.max_y, box.max_z})
        result += (result.empty() ? "" : ",") + std::to_string(std::bit_cast<std::int64_t>(value));
    return result;
}

std::string range_text(const std::vector<plant_row_range>& ranges) {
    std::string result;
    for (const auto& range : ranges) {
        std::string words;
        for (const auto value : {range.min_x, range.min_z, range.max_x, range.max_z})
            words += (words.empty() ? "" : ",") + std::to_string(std::bit_cast<std::int32_t>(value));
        result += (result.empty() ? "" : ";") + words;
    }
    return result;
}

} // namespace

TEST_CASE("a chunk summary agrees with the managed foliage batch and handoff" *
          doctest::test_suite("map_plant_chunk_summary")) {
    bool fused = false;
    traced_chunk chunk;
    std::size_t summaries = 0, handoffs = 0, number = 0;
    for (const auto& line : map_session::lines_of("fixtures/map/plant-chunk-summary.tsv")) {
        CAPTURE(++number);
        const auto row = map_session::split(line, '\t');
        if (row[0] == "F") {
            fused = row[1] == "1";
        } else if (row[0] == "K") {
            chunk = {};
            chunk.layer = unhex(row[1]);
            chunk.key = {number_of<std::int32_t>(row[2]), number_of<std::int32_t>(row[3])};
        } else if (row[0] == "E") {
            chunk.ids.push_back(unhex(row[1]));
            chunk.boxes.push_back(singles<8>(row[2]));
        } else if (row[0] == "R") {
            chunk.add_row(unhex(row[1]), singles<20>(row[2]));
        } else {
            const auto result = chunk.summarize(fused);
            CHECK(static_cast<int>(result.status) == number_of<int>(row[1]));
            const auto* summary = result.summary ? &*result.summary : nullptr;
            if (row[0] == "H") {
                ++handoffs;
                REQUIRE((summary != nullptr) == (row[2] != "-"));
                if (summary != nullptr)
                    CHECK(bounds_text(summary->bounds) == row[2]);
                continue;
            }
            ++summaries;
            if (row[2] == "-") {
                CHECK(summary == nullptr);
                continue;
            }
            REQUIRE(summary != nullptr);
            REQUIRE(row.size() == 6);
            CHECK(anchor_text(summary->anchor) == row[2]);
            CHECK(bounds_text(summary->bounds) == row[3]);
            CHECK(range_text(summary->ranges) == row[4]);
            CHECK(summary->digest == row[5]);
        }
    }
    CHECK(summaries > 0);
    CHECK(handoffs > 0);
}

TEST_CASE("a plant model needs an extent that has its units and holds all of it" *
          doctest::test_suite("map_plant_chunk_summary")) {
    asset_descriptor asset;
    asset.id = "fir";
    asset.source_units_to_metres = .5F;
    asset.render_bounds = {{-1, 0, -2}, {1, 4, 2}};
    asset.lod_bounds = {{-1, 0, -2}, {1, 5, 2}};
    const plant_model_extent exact{"fir", {-1, 0, -2}, {1, 5, 2}, .5F, .25F};
    CHECK(plant_extent_fits(asset, exact, .25));
    // Each change breaks one rule.
    constexpr auto nan = std::numeric_limits<float>::quiet_NaN();
    const std::array<void (*)(plant_model_extent&), 12> changes{
        [](plant_model_extent& extent) { extent.units_to_metres = 1; },
        [](plant_model_extent& extent) { extent.minimum.x = -.5F; },
        [](plant_model_extent& extent) { extent.minimum.y = .5F; },
        [](plant_model_extent& extent) { extent.minimum.z = -1.5F; },
        [](plant_model_extent& extent) { extent.maximum.x = .5F; },
        [](plant_model_extent& extent) { extent.maximum.y = 3; },
        [](plant_model_extent& extent) { extent.maximum.y = 4.5F; },
        [](plant_model_extent& extent) { extent.maximum.z = 1.5F; },
        [](plant_model_extent& extent) { extent.maximum.z = std::numeric_limits<float>::infinity(); },
        [](plant_model_extent& extent) { extent.motion_padding = .5F; },
        [](plant_model_extent& extent) { extent.motion_padding = -.25F; },
        [](plant_model_extent& extent) { extent.motion_padding = nan; }};
    for (std::size_t row = 0; row < changes.size(); ++row) {
        CAPTURE(row);
        auto changed = exact;
        changes[row](changed);
        CHECK_FALSE(plant_extent_fits(asset, changed, .25));
    }
}
