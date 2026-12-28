#include "map_prefab_inventory_trace.hpp"
#include "worlddata/map/scene_capture_checks.hpp"
#include "worlddata/map/scene_foliage_window.hpp"
#include "worlddata/map/surface_scope.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <array>
#include <bit>
#include <charconv>
#include <fstream>
#include <ostream>
#include <string>
#include <string_view>

namespace {
using namespace map_prefab_inventory_trace;

template <typename T> T integer(std::string_view text) {
    T value{};
    const auto end = text.data() + text.size();
    const auto result = std::from_chars(text.data(), end, value);
    REQUIRE(result.ec == std::errc{});
    REQUIRE(result.ptr == end);
    return value;
}

template <typename Rows, typename Text> std::string joined(const Rows& rows, Text text) {
    std::string result;
    for (const auto& row : rows) {
        if (!result.empty())
            result.push_back(',');
        result.append(text(row));
    }
    return result;
}

struct scene_source {
    std::unique_ptr<open_map> map;
    std::shared_ptr<const scene_generation> generation;
};

scene_source capture(std::string_view name, std::string_view form) {
    const auto folder = std::filesystem::path("fixtures/map/maps") / name;
    auto opened = form == "whole" ? open_map::from_file((folder / "whole.json").string())
                                  : open_map::from_folder((folder / "tiled").string());
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    auto map = std::get<std::unique_ptr<open_map>>(std::move(opened));
    const auto lease = map->lease();
    const auto assets = verify_assets(source(*lease.picture().root, name));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(assets));
    const auto generation = scene_generation::capture(*map, std::get<std::shared_ptr<const verified_assets>>(assets));
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(generation));
    return {std::move(map), std::get<std::shared_ptr<const scene_generation>>(generation)};
}

scene_scope scope_for(double x, double z, double width, double padding) {
    constexpr static std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    return {{{}, {-64, -64}, {64, 64}, {}, {}, roles, {}, {}},
            {x, -4, z, x + width, 4, z + width},
            scene_channels::all,
            padding};
}

void check_demand(const scene_source& source, std::span<const std::string_view, 11> row) {
    const auto x = integer<std::int32_t>(row[1]), z = integer<std::int32_t>(row[2]),
               width = integer<std::int32_t>(row[3]);
    const auto pad = std::bit_cast<double>(integer<std::int64_t>(row[4]));
    const auto result = plan_scene_foliage(*source.map, source.generation, scope_for(x, z, width, pad));
    REQUIRE(std::holds_alternative<scene_foliage_window>(result));
    const auto& window = std::get<scene_foliage_window>(result);
    CHECK(window.scope_digest == row[5]);
    const khaoz::fp::FpScope scope;
    const auto digest = scene_scope_identity(scope, window.dependency_scope,
                                             scene_value(scope_digest(window.dependency_scope.surfaces)));
    CHECK(digest == row[6]);
    CHECK(window.chunk_descriptors == integer<std::size_t>(row[7]));
    CHECK(joined(window.chunks, [](const auto& row) {
              return std::string(row.layer->id) + "/" + std::to_string(row.key.x) + "/" + std::to_string(row.key.z);
          }) == row[8]);
    CHECK(joined(window.owners, [](const auto& key) { return std::string(key.kind) + ":" + std::string(key.id); }) ==
          row[9]);
    CHECK(joined(window.seats, [](const auto& seat) { return scene_value(scope_digest(seat)); }) ==
          (row[10] == "-" ? std::string_view{} : row[10]));

    const auto dependency =
        discover_scene(*source.map, source.generation, window.dependency_scope, window.limits, window.demand());
    CHECK(dependency.scope_digest == digest);
}

void check_refusal(const scene_source& source, std::span<const std::string_view, 7> row) {
    const auto bytes = integer<std::int64_t>(row[2]);
    const scene_foliage_limits foliage{.chunks = integer<std::int32_t>(row[1])};
    const auto result = plan_scene_foliage(*source.map, source.generation, scope_for(0, 0, 4, 0),
                                           {.prepared_bytes = bytes, .foliage = foliage});
    REQUIRE(std::holds_alternative<scene_foliage_window_failure>(result));
    const auto& failure = std::get<scene_foliage_window_failure>(result);
    CHECK(failure.status == scene_status::capacity_exceeded);
    REQUIRE(failure.detail.has_value());
    CHECK(failure.detail->budget().view() == row[3]);
    CHECK(failure.detail->actual_count() == integer<std::int64_t>(row[4]));
    CHECK(failure.detail->limit() == integer<std::int64_t>(row[5]));
    CHECK(failure.chunk_descriptors == integer<std::uint64_t>(row[6]));
}

} // namespace

TEST_CASE("foliage windows request managed chunks, owners and dependency scopes" *
          doctest::test_suite("map_scene_foliage_window_seeds")) {
    std::ifstream input("fixtures/map/scene-foliage-demand.tsv");
    REQUIRE(input.good());
    scene_source source;
    std::size_t comparisons = 0;
    for (std::string line; std::getline(input, line);) {
        if (!line.empty() && line.back() == '\r')
            line.pop_back();
        if (line.starts_with("G\t")) {
            const auto row = columns<3>(line, '\t');
            source = capture(row[1], row[2]);
        } else {
            CAPTURE(line);
            REQUIRE(source.map != nullptr);
            if (line.starts_with("Q\t"))
                check_demand(source, columns<11>(line, '\t'));
            else
                check_refusal(source, columns<7>(line, '\t'));
            ++comparisons;
        }
    }
    CHECK(comparisons == 96);
}
