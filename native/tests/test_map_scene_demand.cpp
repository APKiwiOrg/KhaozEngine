#include "map_prefab_inventory_trace.hpp"
#include "worlddata/map/filled.hpp"
#include "worlddata/map/scene_demand.hpp"

#include <doctest/doctest.h>

#include <charconv>
#include <fstream>
#include <ostream>
#include <string>
#include <string_view>

namespace {
using namespace map_prefab_inventory_trace;

std::int32_t demand_number(std::string_view text) {
    std::int32_t value{};
    const auto result = std::from_chars(text.data(), text.data() + text.size(), value);
    REQUIRE(result.ec == std::errc{});
    REQUIRE(result.ptr == text.data() + text.size());
    return value;
}

std::string demand_keys(std::span<const scene_dependency_key> keys) {
    std::string text;
    for (const auto key : keys) {
        if (!text.empty())
            text.push_back(',');
        text.append(key.kind).append(":").append(key.id);
    }
    return text;
}

std::string_view demand_status(scene_status status) noexcept {
    switch (status) {
    case scene_status::ready:
        return "CompleteForScope";
    case scene_status::invalid:
        return "Invalid";
    case scene_status::incomplete:
        return "Incomplete";
    case scene_status::missing:
        return "Missing";
    case scene_status::corrupt:
        return "Corrupt";
    case scene_status::stale:
        return "Stale";
    case scene_status::not_representable:
        return "NotRepresentable";
    case scene_status::capacity_exceeded:
        return "CapacityExceeded";
    case scene_status::out_of_memory:
        return "OutOfMemory";
    }
    return {};
}

struct demand_fixture {
    std::string_view scene;
    std::string_view form;
    std::string_view payload = "-";
};

std::unique_ptr<open_map> demand_map(demand_fixture input) {
    const auto folder = std::filesystem::path("fixtures/map/maps") / input.scene;
    auto result = input.payload != "-"    ? open_map::from_memory(input.payload)
                  : input.form == "whole" ? open_map::from_file((folder / "whole.json").string())
                                          : open_map::from_folder((folder / "tiled").string());
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(result));
    return std::get<std::unique_ptr<open_map>>(std::move(result));
}

scene_capture_result demand_source(const open_map& map, std::string_view scene, scene_scan_limits limits = {}) {
    const auto lease = map.lease();
    const auto verified = verify_assets(source(*lease.picture().root, scene));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(verified));
    return scene_generation::capture(map, std::get<std::shared_ptr<const verified_assets>>(verified), limits);
}

} // namespace

TEST_CASE("owner demand follows managed draw and physical windows" * doctest::test_suite("map_scene_demand")) {
    std::ifstream input("fixtures/map/scene-demand.tsv");
    REQUIRE(input.good());
    std::string line, scene, form;
    std::unique_ptr<open_map> map;
    std::optional<scene_capture_result> captured;
    const std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    std::size_t cases = 0;
    while (std::getline(input, line)) {
        if (!line.empty() && line.back() == '\r')
            line.pop_back();
        auto row = columns<14>(line, '\t');
        const auto next = row.back().find('\t');
        const auto payload = next == std::string_view::npos ? std::string_view("-") : row.back().substr(next + 1);
        row.back() = row.back().substr(0, next);
        CAPTURE(row[0]);
        CAPTURE(row[1]);
        CAPTURE(row[2]);
        CAPTURE(row[5]);
        if (scene != row[0] || form != row[1]) {
            scene = row[0];
            form = row[1];
            map = demand_map({.scene = scene, .form = form, .payload = payload});
            captured = demand_source(*map, scene);
        }
        REQUIRE(captured.has_value());
        const auto& capture = filled(captured);
        const auto* refused = std::get_if<scene_capture_failure>(&capture);
        if (row[2] == "capture") {
            REQUIRE(refused != nullptr);
            CHECK(demand_status(refused->status) == row[6]);
            continue;
        }
        CHECK(refused == nullptr);
        if (refused)
            continue;
        const auto generation = std::get<std::shared_ptr<const scene_generation>>(capture);
        const auto numbers = columns<9>(row[3], ',');
        std::array<int, 9> bounds{};
        std::ranges::transform(numbers, bounds.begin(), demand_number);
        scene_scope scope{};
        scope.surfaces.minimum = {static_cast<float>(bounds[0]), static_cast<float>(bounds[1])};
        scope.surfaces.maximum = {static_cast<float>(bounds[2]), static_cast<float>(bounds[3])};
        scope.surfaces.roles = roles;
        scope.draw = {static_cast<double>(bounds[4]), -20, static_cast<double>(bounds[5]),
                      static_cast<double>(bounds[6]), 20,  static_cast<double>(bounds[7])};
        scope.channels = static_cast<scene_channels>(demand_number(row[4]));
        scope.motion_padding = bounds[8];
        const bool missing_owner = row[2] == "foliage-unavailable" || row[2].starts_with("foliage-bytes-");
        const std::array seeds{scene_dependency_key{"Placement", missing_owner ? "absent" : "roof"}};
        const std::array seats{scope.surfaces};
        const auto foliage = row[2].starts_with("foliage-")
                                 ? std::optional(scene_foliage_demand{seeds, row[2] == "foliage-seat"
                                                                                 ? std::span<const space_scope>(seats)
                                                                                 : std::span<const space_scope>{}})
                                 : std::nullopt;
        scene_demand_limits limits{.selected_resources = demand_number(row[5])};
        if (row[2] == "foliage-bytes-equal")
            limits.prepared_bytes = 652;
        if (row[2] == "foliage-bytes-below")
            limits.prepared_bytes = 651;
        if (row[2] == "foliage-placement-limit")
            limits.foliage = scene_foliage_limits{.placements = 0};
        const auto answer = discover_scene(*map, generation, scope, limits, foliage);
        const auto status = row[6] == "WholeWorldComplete" ? "CompleteForScope" : row[6];
        CHECK(demand_status(answer.status) == status);
        CHECK(answer.scope_digest == row[7]);
        CHECK(demand_keys(answer.required) == row[8]);
        CHECK(demand_keys(answer.unavailable) == row[9]);
        CHECK(answer.memberships == static_cast<std::uint64_t>(demand_number(row[10])));
        CHECK(answer.nodes_visited == static_cast<std::uint64_t>(demand_number(row[11])));
        if (row[12] != "-") {
            REQUIRE(answer.detail.has_value());
            const auto& detail = filled(answer.detail);
            CHECK(detail.budget().view() == row[12]);
            CHECK(detail.actual_count() == demand_number(row[13]));
        }
        ++cases;
    }
    CHECK(cases > 0);
}

TEST_CASE("merged scene rows follow owner order and retain the captured backing" *
          doctest::test_suite("map_scene_demand")) {
    const auto map = demand_map({.scene = "shore", .form = "tiled"});
    auto source = demand_source(*map, "shore");
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(source));
    auto captured = std::get<std::shared_ptr<const scene_generation>>(std::move(source));
    constexpr std::array<std::string_view, 3> owners{"RoofLink:shore-roof", "Placement:roof", "Placement:door"};
    auto selected = merge_scene_owners(captured, owners);
    captured.reset();
    REQUIRE(std::holds_alternative<scene_merge_result>(selected));
    const auto& input = std::get<scene_merge_result>(selected).authored;
    REQUIRE(input.placements.has_value());
    const auto placements = filled(input.placements);
    REQUIRE(placements.size() == 2);
    CHECK(placements[0].id == "door");
    CHECK(placements[1].id == "roof");
    REQUIRE(input.roof_links.has_value());
    const auto links = filled(input.roof_links);
    REQUIRE(links.size() == 1);
    CHECK(links.front().id == "shore-roof");
    REQUIRE(input.roofs.has_value());
    const auto roofs = filled(input.roofs);
    REQUIRE(roofs.size() == 1);
    CHECK(roofs.front().id == "roof");
    REQUIRE(input.storeys.has_value());
    const auto storeys = filled(input.storeys);
    REQUIRE(storeys.size() == 1);
    CHECK(storeys.front().id == "lower-storey");
}
