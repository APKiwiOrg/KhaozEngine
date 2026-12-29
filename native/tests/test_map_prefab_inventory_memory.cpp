#include "counted_allocations.hpp"
#include "failing_allocations.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "worlddata/map/root_surfaces.hpp"
#include "worlddata/map/verified_assets.hpp"

#include <doctest/doctest.h>

#include <array>
#include <optional>
#include <string_view>
#include <variant>

namespace {

using namespace map_prefab_inventory_trace;
namespace counted = khaoz::test;

template <typename Run> void sweep(Run run) {
    bool clean = true;
    counted::fail_each_allocation([] {},
                                  [&] {
                                      const auto baseline = counted::live_bytes();
                                      const auto result = run();
                                      const auto* error = std::get_if<refusal>(&result);
                                      clean &= counted::live_bytes() == baseline;
                                      return error != nullptr && error->reason == refusal_reason::out_of_memory;
                                  });
    CHECK(clean);
}

} // namespace

TEST_CASE("failed prefab inventory allocations leave the decoded map and graph intact" *
          doctest::test_suite("map_prefab_inventory_allocations")) {
    constexpr std::string_view payload = R"({"payloadVersion":1,"id":"model","children":[
        {"type":"Storey","key":{"kind":"Storey","key":"s"},"name":"S"}]})";
    const auto pin = hex_text(khaoz::worlddata::sha256(std::as_bytes(std::span(payload))));
    const auto manifest = std::string(R"({"payloadVersion":1,"assets":[],"resources":[{"reference":{
        "id":"model","path":"model","sha256":")") +
                          pin + R"(","payloadVersion":1},"kind":"Prefab","dependencies":[]}]})";
    const auto root_pin = hex_text(khaoz::worlddata::sha256(std::as_bytes(std::span(manifest))));
    const std::array<std::optional<asset_reference_input>, 1> roots{asset_reference_input{"root", "root", root_pin, 1}};
    const auto graph_assets = graph(
        roots, [&](const asset_reference& row) { return row.id == "root" ? std::string_view(manifest) : payload; });
    constexpr auto text = R"({"formatVersion":9,"id":"memory","terrain":{},
        "bounds":{"minX":0,"minZ":0,"maxX":64,"maxZ":64},
        "prefabs":{"payloadVersion":1,"expansionVersion":1,"instances":[{"id":"inst","resourceId":"model",
        "resourceSha256":"pin","transform":{"position":{"x":0,"y":0,"z":0},"yawRadians":0,"scale":1},
        "bindings":{"entries":[]},"overrides":[]}],"transfers":[]}})";
    const auto parsed = read_map_root(text);
    REQUIRE(std::holds_alternative<std::shared_ptr<const map_root>>(parsed));
    const auto& document = *std::get<std::shared_ptr<const map_root>>(parsed);
    const auto verified = verify_assets(graph_assets);
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(verified));
    const prefab_inventory_input input{document, *std::get<std::shared_ptr<const verified_assets>>(verified), {}};
    REQUIRE(std::holds_alternative<prefab_expansion_work>(count_prefab_inventory(input)));
    sweep([&] { return count_prefab_inventory(input); });
}

TEST_CASE("a failed byte measurement releases the writer scratch" *
          doctest::test_suite("map_prefab_inventory_allocations")) {
    const prefab_child child{
        {"Storey", "storey"}, std::string_view("living \xF0\x9F\xA7\xB1"), {{0, 0, 0}, 0, 1}, {}, "Storey"};
    REQUIRE(std::holds_alternative<std::int64_t>(measure_prefab_child(child)));
    sweep([&] { return measure_prefab_child(child); });
}
