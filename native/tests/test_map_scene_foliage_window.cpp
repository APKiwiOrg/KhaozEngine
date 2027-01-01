#include "map_prefab_inventory_trace.hpp"
#include "worlddata/map/refusal_error.hpp"
#include "worlddata/map/scene_capture_checks.hpp"
#include "worlddata/map/scene_foliage_capture.hpp"
#include "worlddata/map/scene_foliage_index.hpp"
#include "worlddata/map/scene_foliage_window.hpp"
#include "worlddata/map/surface_scope.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <array>
#include <bit>
#include <fstream>
#include <optional>
#include <ostream>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace {
using namespace map_prefab_inventory_trace;

template <typename T> T integer(std::string_view text) {
    T value{};
    REQUIRE(parse_integer(text, value));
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

struct opened_scene {
    std::unique_ptr<open_map> map;
    std::shared_ptr<const scene_generation> generation;
};

opened_scene capture(std::string_view name, bool whole) {
    const auto folder = std::filesystem::path("fixtures/map/maps") / name;
    auto opened = whole ? open_map::from_file((folder / "whole.json").string())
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

void check_demand(const opened_scene& source, std::span<const std::string_view, 12> row) {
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
    CHECK(window.owner_candidates == integer<std::uint64_t>(row[8]));
    CHECK(joined(window.chunks, [](const auto& chunk) {
              return std::string(chunk.layer_id) + "/" + std::to_string(chunk.key.x) + "/" +
                     std::to_string(chunk.key.z);
          }) == row[9]);
    CHECK(joined(window.owners, [](const auto& key) { return std::string(key.kind) + ":" + std::string(key.id); }) ==
          row[10]);
    CHECK(joined(window.seats, [](const auto& seat) { return scene_value(scope_digest(seat)); }) ==
          (row[11] == "-" ? std::string_view{} : row[11]));

    const auto dependency =
        discover_scene(*source.map, source.generation, window.dependency_scope, window.limits, window.demand());
    CHECK(dependency.scope_digest == digest);
}

void check_refusal(const opened_scene& source, std::span<const std::string_view, 7> row) {
    const auto bytes = integer<std::int64_t>(row[2]);
    const scene_foliage_limits foliage{.chunks = integer<std::int32_t>(row[1])};
    const auto result = plan_scene_foliage(*source.map, source.generation, scope_for(0, 0, 4, 0),
                                           {.prepared_bytes = bytes, .foliage = foliage});
    REQUIRE(std::holds_alternative<scene_foliage_window_failure>(result));
    const auto& failure = std::get<scene_foliage_window_failure>(result);
    CHECK(failure.status == scene_status::capacity_exceeded);
    REQUIRE(failure.detail.has_value());
    const auto detail = failure.detail.value_or(refusal(refusal_reason::prefab_state_unreadable));
    CHECK(detail.budget().view() == row[3]);
    CHECK(detail.actual_count() == integer<std::int64_t>(row[4]));
    CHECK(detail.limit() == integer<std::int64_t>(row[5]));
    CHECK(failure.chunk_descriptors == integer<std::uint64_t>(row[6]));
}

} // namespace

TEST_CASE("foliage windows match managed work, chunks, owners and dependency scopes" *
          doctest::test_suite("map_scene_foliage_window_seeds")) {
    std::ifstream input("fixtures/map/scene-foliage-demand.tsv");
    REQUIRE(input.good());
    opened_scene source;
    std::size_t comparisons = 0;
    for (std::string line; std::getline(input, line);) {
        if (!line.empty() && line.back() == '\r')
            line.pop_back();
        if (line.starts_with("G\t")) {
            CAPTURE(line);
            const auto row = columns<4>(line, '\t');
            source = capture(row[1], row[2] == "whole");
            CHECK(source.generation->foliage_metadata().rule_checks() == integer<std::uint64_t>(row[3]));
        } else {
            CAPTURE(line);
            REQUIRE(source.map != nullptr);
            if (line.starts_with("Q\t"))
                check_demand(source, columns<12>(line, '\t'));
            else
                check_refusal(source, columns<7>(line, '\t'));
            ++comparisons;
        }
    }
    CHECK(comparisons == 96);
}

TEST_CASE("a foliage window counts overlapping owner rows and visits each key once per layer" *
          doctest::test_suite("map_scene_foliage_window_seeds")) {
    constexpr std::size_t owner_count = 16;
    std::array<foliage_bounds, owner_count> bounds;
    bounds.fill({0, 0, 8, 8});
    scene_foliage_index index;
    index.build(bounds);
    std::array<std::uint32_t, owner_count> emitted{};
    std::size_t candidates = 0;
    const foliage_query_progress progress{
        emitted, 1, &candidates, [](void* state, std::size_t steps) { *static_cast<std::size_t*>(state) += steps; }};
    std::size_t exact = 0, visiting = 0;
    for (const double offset : {0., 1., 2., 3.}) {
        const foliage_bounds chunk{offset, 0, offset + 1, 1};
        exact += index.query(chunk).rows.size();
        visiting += index.query(chunk, &progress).rows.size();
    }
    CHECK(exact == 4 * owner_count);
    CHECK(visiting == owner_count);
    CHECK(candidates >= exact);

    const std::array<foliage_bounds, 2> authored_order{{{64, 0, 65, 1}, {-64, 0, -63, 1}}};
    index.build(authored_order);
    const std::vector<std::size_t> first_seen{0, 1};
    CHECK(index.query({-128, -1, 128, 2}).rows == first_seen);

    const auto input = capture("shore", true);
    const auto scope = scope_for(-4, -4, 12, 0);
    const auto result = plan_scene_foliage(*input.map, input.generation, scope);
    const auto* window = std::get_if<scene_foliage_window>(&result);
    REQUIRE(window != nullptr);
    REQUIRE(window->owner_candidates > 0);
    const auto count = static_cast<std::int32_t>(window->owner_candidates);
    const auto refused = plan_scene_foliage(*input.map, input.generation, scope, {}, count - 1);
    const auto* failure = std::get_if<scene_foliage_window_failure>(&refused);
    REQUIRE(failure != nullptr);
    CHECK(failure->status == scene_status::capacity_exceeded);
    REQUIRE(failure->detail.has_value());
    const auto detail = failure->detail.value_or(refusal(refusal_reason::prefab_state_unreadable));
    CHECK(detail.budget().view() == "MaxFoliageOwnerWork");
    CHECK(detail.actual_count() == count);
    CHECK(detail.limit() == count - 1);
}

TEST_CASE("generation admits rule checks before projecting a placement" *
          doctest::test_suite("map_scene_foliage_window_seeds")) {
    const auto input = capture("shore", true);
    const auto* foliage_data = input.generation->lease().picture().root->foliage();
    REQUIRE(foliage_data != nullptr);
    REQUIRE_FALSE(foliage_data->layers.empty());
    REQUIRE_FALSE(foliage_data->layers.front().rules.empty());
    const auto& rule = foliage_data->layers.front().rules.front();
    prefab_placement placed{};
    placed.id = "probe";
    placed.asset_id = rule.asset_id;
    if (rule.placement_tag)
        placed.tags.push_back(*rule.placement_tag);
    placed.scale = 1;
    const prefab_child child{{"Placement", "probe"}, std::move(placed), {}, {}, {}};
    constexpr effective_transform pose{0, 0, 0, 0, 1};
    scene_owners output;
    scene_scan scan;
    scene_foliage_metadata metadata;
    scene_foliage_capture bounded(foliage_data, input.generation->assets().graph(), output, scan, metadata, 0);
    std::optional<refusal> stopped;
    try {
        bounded.add_child(child, pose);
    } catch (const refusal_error& error) {
        stopped = error.detail;
    }
    REQUIRE(stopped.has_value());
    const auto detail = stopped.value_or(refusal(refusal_reason::prefab_state_unreadable));
    CHECK(detail.budget().view() == "MaxFoliageRuleChecks");
    CHECK(detail.actual_count() == 1);
    CHECK(detail.limit() == 0);
    scene_foliage_capture control(foliage_data, input.generation->assets().graph(), output, scan, metadata);
    CHECK_NOTHROW(control.add_child(child, pose));
}
