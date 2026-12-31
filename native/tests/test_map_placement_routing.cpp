#include "map_placement_trace_scene.hpp"
#include "worlddata/map/placement_routing.hpp"

#include <doctest/doctest.h>

#include <array>
#include <fstream>
#include <ostream>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace {

namespace map = khaoz::worlddata::map;
namespace trace = map_prefab_inventory_trace;

std::string ready_routes(std::span<const map::routed_placement> routes) {
    constexpr std::array<std::string_view, 3> names{"Ordinary", "Cluster", "Animated"};
    std::string result("CompleteForScope\t");
    bool first = true;
    for (const auto& route : routes) {
        if (!first)
            result.push_back(',');
        first = false;
        result.append(route.placement->id).push_back('/');
        result.append(names.at(static_cast<std::size_t>(route.route)));
    }
    return result;
}

std::string routed(const map::scoped_scene& roofs, const map::scoped_scene& plain, std::string_view test,
                   std::string_view asset) {
    std::vector<std::string_view> animated;
    if (test == "animated" || test == "animated-roof" || test == "animated-unclustered-layer" ||
        test == "animated-cluster")
        animated.push_back(asset);
    else if (test == "unknown-animated")
        animated.push_back("absent-asset");
    else if (test == "blank-animated")
        animated.push_back("\xe2\x80\x83");
    std::array assets{test == "unknown-layer-asset" ? std::string_view{"absent-asset"} : asset};
    std::vector<map::placement_layer_routing> layers;
    if (test == "cluster" || test == "animated-unclustered-layer" || test == "animated-cluster" ||
        test == "unknown-layer-asset" || test == "lod-count") {
        const auto* descriptor = roofs.generation().assets().graph().find_asset(asset);
        REQUIRE(descriptor);
        const auto lods = test == "lod-count" ? descriptor->lod_resource_ids.size() + 1 : 0;
        layers.push_back({"props", assets, lods, test != "animated-unclustered-layer"});
    }
    const auto& scene = test == "animated-roof" || test == "ordinary" || test == "cluster" ||
                                test == "unknown-layer-asset" || test == "lod-count"
                            ? roofs
                            : plain;
    const auto routes = map::route_placements(scene, {layers, animated});
    if (const auto* fail = std::get_if<map::refusal>(&routes)) {
        CHECK(fail->reason != map::refusal_reason::out_of_memory);
        const auto roof = fail->placement_id().view();
        return "Invalid\t" + (roof.empty() ? "-" : std::string(roof).append("/").append(fail->asset_id().view()));
    }
    return ready_routes(std::get<std::vector<map::routed_placement>>(routes));
}

} // namespace

TEST_CASE("asset, cluster and animated routing agree with the managed partition" *
          doctest::test_suite("map_placement_routing")) {
    const auto scope = map_placement_trace::full_window();
    const auto roofs = map_placement_trace::capture("fixtures/map/maps/shore/whole.json", scope, "shore");
    const auto plain = map_placement_trace::capture("fixtures/map/placement-cell-routing-open.json", scope, "shore");
    std::ifstream input("fixtures/map/placement-cell-routing.tsv");
    std::string line;
    REQUIRE(std::getline(input, line));
    std::size_t count = 0;
    while (std::getline(input, line)) {
        const auto fields = trace::columns<3>(line, '\t');
        CAPTURE(fields[0]);
        CHECK(routed(*roofs.window.scene, *plain.window.scene, fields[0], fields[1]) == fields[2]);
        ++count;
    }
    CHECK(count > 0);

    const std::array<std::string_view, 1> missing{"absent-asset"};
    const std::array layers{map::placement_layer_routing{"first", missing, 0, true},
                            map::placement_layer_routing{"later", missing, 0, true}};
    for (const auto bytes : {0, 4096}) {
        CAPTURE(bytes);
        map::scene_acquisition_limits limits;
        limits.demand.prepared_bytes = bytes;
        map::scene_acquisition_admission admission(limits);
        auto memory = admission.begin();
        const auto result = map::route_placements(*plain.window.scene, {layers, {}}, &memory);
        const auto* refusal = std::get_if<map::refusal>(&result);
        REQUIRE(refusal);
        CHECK(refusal->reason == map::refusal_reason::value_outside_range);
        CHECK(refusal->layer_id().view() == "later");
        CHECK(refusal->asset_id().view() == "absent-asset");
    }
}
