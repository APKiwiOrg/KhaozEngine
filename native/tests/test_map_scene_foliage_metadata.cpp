#include "map_prefab_inventory_trace.hpp"
#include "worlddata/map/scene_foliage_metadata.hpp"
#include "worlddata/map/scene_generation.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <bit>
#include <charconv>
#include <fstream>
#include <ostream>
#include <string>
#include <string_view>

namespace {
using namespace map_prefab_inventory_trace;

std::int32_t read_integer(std::string_view text) {
    std::int32_t value{};
    const auto end = text.data() + text.size();
    const auto result = std::from_chars(text.data(), end, value);
    REQUIRE(result.ec == std::errc{});
    REQUIRE(result.ptr == end);
    return value;
}

std::string scope_text(const space_scope& scope) {
    std::string out = std::to_string(scope.frame.x) + "," + std::to_string(scope.frame.z);
    for (const auto coordinate : {scope.minimum.x, scope.minimum.z, scope.maximum.x, scope.maximum.z})
        out.append(",").append(std::to_string(std::bit_cast<std::int32_t>(coordinate)));
    return out;
}

template <typename Rows, typename Text> std::string field(const Rows& rows, char separator, Text text) {
    std::string result;
    bool first = true;
    for (const auto& row : rows) {
        if (!first)
            result.push_back(separator);
        first = false;
        result.append(text(row));
    }
    return result;
}

exact_value exact_integer(std::int32_t value) {
    exact_value answer{};
    REQUIRE(exact_value::make(value, 1, answer) == exact_status::ok);
    return answer;
}

std::shared_ptr<const scene_generation> capture(std::string_view name, std::string_view form) {
    const auto folder = std::filesystem::path("fixtures/map/maps") / name;
    auto opened = form == "whole" ? open_map::from_file((folder / "whole.json").string())
                                  : open_map::from_folder((folder / "tiled").string());
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    const auto& map = *std::get<std::unique_ptr<open_map>>(opened);
    const auto lease = map.lease();
    const auto assets = verify_assets(source(*lease.picture().root, name));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(assets));
    const auto generation = scene_generation::capture(map, std::get<std::shared_ptr<const verified_assets>>(assets));
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(generation));
    return std::get<std::shared_ptr<const scene_generation>>(generation);
}

void compare_query(const scene_generation& generation, std::span<const std::string_view, 13> row) {
    const khaoz::fp::FpScope scope;
    const auto* block = generation.lease().picture().root->foliage();
    REQUIRE(block != nullptr);
    const auto layer = std::ranges::find(block->layers, row[1], &foliage::layer::id);
    REQUIRE(layer != block->layers.end());
    const foliage::coord chunk{read_integer(row[2]), read_integer(row[3])};
    const auto x = read_integer(row[4]), z = read_integer(row[5]), width = read_integer(row[6]);
    const membership_rect query{{exact_integer(x), exact_integer(z)},
                                {exact_integer(x + width), exact_integer(z + width)}};
    const foliage_bounds bounds{static_cast<double>(x), static_cast<double>(z), static_cast<double>(x + width),
                                static_cast<double>(z + width)};
    const auto& metadata = generation.foliage_metadata();
    const auto floors = metadata.floors_for(scope, *layer, chunk);
    CHECK(field(floors.floors, ',', [](const auto& floor) { return floor.id; }) == row[7]);
    const auto halo = 3.0 * floors.cell + 0.01 + floors.clearance;
    const auto support = foliage_scope(foliage_chunk_bounds(scope, *layer, chunk).padded(halo), {});
    CHECK(scope_text(support) == row[8]);
    const auto owners = metadata.owners_for(scope, *layer, query);
    CHECK(field(owners, ',', [](const auto key) { return std::string(key.kind) + ":" + std::string(key.id); }) ==
          row[9]);
    CHECK(field(owners, ';', [&](const auto key) {
              const auto seat = metadata.seat_for(scope, *layer, key, {});
              return seat ? scope_text(*seat) : "-";
          }) == row[10]);
    CHECK(metadata.mask_candidates(layer->id, bounds) == static_cast<std::size_t>(read_integer(row[11])));
    CHECK(metadata.placement_candidates(bounds) == static_cast<std::size_t>(read_integer(row[12])));
}

} // namespace

TEST_CASE("the captured foliage index returns managed floor, proxy and seat rows" *
          doctest::test_suite("map_scene_foliage_metadata_seeds")) {
    std::ifstream trace("fixtures/map/scene-foliage-metadata.tsv");
    REQUIRE(trace.good());
    std::shared_ptr<const scene_generation> generation;
    std::size_t generations = 0;
    std::size_t windows = 0;
    for (std::string line; std::getline(trace, line);) {
        if (!line.empty() && line.back() == '\r')
            line.pop_back();
        if (line.starts_with("G\t")) {
            const auto row = columns<4>(line, '\t');
            CAPTURE(row[1]);
            CAPTURE(row[2]);
            generation = capture(row[1], row[2]);
            const auto* block = generation->lease().picture().root->foliage();
            CHECK((block ? block->layers.size() : 0) == static_cast<std::size_t>(read_integer(row[3])));
            ++generations;
        } else {
            CAPTURE(line);
            REQUIRE(generation != nullptr);
            compare_query(*generation, columns<13>(line, '\t'));
            ++windows;
        }
    }
    CHECK(generations == 15);
    CHECK(windows == 72);
}
