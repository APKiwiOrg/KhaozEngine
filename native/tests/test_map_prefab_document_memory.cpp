#include "counted_allocations.hpp"
#include "failing_allocations.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "worlddata/map/prefab_document_rules.hpp"
#include "worlddata/map/root_surfaces.hpp"
#include "worlddata/map/verified_assets.hpp"

#include <doctest/doctest.h>

#include <string_view>

namespace {

using namespace map_prefab_inventory_trace;

template <typename Check> void sweep_document(Check check) {
    bool clean = true;
    khaoz::test::fail_each_allocation([] {},
                                      [&] {
                                          const auto baseline = khaoz::test::live_bytes();
                                          bool exhausted = false;
                                          {
                                              const auto result = check();
                                              if (result)
                                                  if (const auto* error = std::get_if<refusal>(&*result))
                                                      exhausted = error->reason == refusal_reason::out_of_memory;
                                          }
                                          clean &= khaoz::test::live_bytes() == baseline;
                                          return exhausted;
                                      });
    CHECK(clean);
}
} // namespace

TEST_CASE("failed document checks release draft indexes and findings" *
          doctest::test_suite("map_prefab_document_allocations")) {
    using namespace khaoz::worlddata::map;
    constexpr std::string_view text = R"({"formatVersion":9,"id":"memory","terrain":{},
        "bounds":{"minX":0,"minZ":0,"maxX":64,"maxZ":64},"supportRecipe":"AuthoredBindingsV2",
        "resolverIdentity":{"payloadVersion":1,"resolverVersion":2},
        "prefabs":{"payloadVersion":1,"expansionVersion":1,"instances":[{"id":"origin","resourceId":"model",
        "resourceSha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
        "transform":{"position":{"x":0,"y":0,"z":0},"yawRadians":0,"scale":1},"removed":true,"unpacked":true,
        "bindings":{"entries":[{"child":{"kind":"Placement","key":"p"},"worldId":"placed","numericId":null,"removed":false}]},
        "overrides":[]}],"transfers":[{"instanceId":"origin",
        "binding":{"child":{"kind":"Placement","key":"p"},"worldId":"placed","numericId":null,"removed":false}}]}})";
    const auto parsed = read_map_root(text);
    REQUIRE(std::holds_alternative<std::shared_ptr<const map_root>>(parsed));
    const auto& root = *std::get<std::shared_ptr<const map_root>>(parsed);
    REQUIRE_FALSE(validate_prefab_document(root).has_value());
    sweep_document([&] { return validate_prefab_document(root); });
}

TEST_CASE("failed verified document checks keep the borrowed asset intact" *
          doctest::test_suite("map_prefab_document_allocations")) {
    constexpr std::string_view payload = R"({"payloadVersion":1,"id":"model","children":[
        {"type":"Storey","key":{"kind":"Storey","key":"s"},"name":"S"}]})";
    const auto pin = hex_text(khaoz::worlddata::sha256(std::as_bytes(std::span(payload))));
    const auto manifest = std::string(R"({"payloadVersion":1,"assets":[],"resources":[{"reference":{
        "id":"model","path":"model","sha256":")") +
                          pin + R"(","payloadVersion":1},"kind":"Prefab","dependencies":[]}]})";
    const auto root_pin = hex_text(khaoz::worlddata::sha256(std::as_bytes(std::span(manifest))));
    const std::array<std::optional<asset_reference_input>, 1> roots{asset_reference_input{"root", "root", root_pin, 1}};
    const auto captured = graph(
        roots, [&](const asset_reference& row) { return row.id == "root" ? std::string_view(manifest) : payload; });
    const auto verified = verify_assets(captured);
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(verified));
    const auto& closure = *std::get<std::shared_ptr<const verified_assets>>(verified);
    const auto text = std::string(R"({"formatVersion":9,"id":"memory","terrain":{},
        "bounds":{"minX":0,"minZ":0,"maxX":64,"maxZ":64},"supportRecipe":"AuthoredBindingsV2",
        "resolverIdentity":{"payloadVersion":1,"resolverVersion":2},
        "prefabs":{"payloadVersion":1,"expansionVersion":1,"instances":[{"id":"inst","resourceId":"model",
        "resourceSha256":")") +
                      pin + R"(","transform":{"position":{"x":0,"y":0,"z":0},"yawRadians":0,"scale":1},
        "bindings":{"entries":[{"child":{"kind":"Storey","key":"s"},"worldId":"live","numericId":null,"removed":false}]},
        "overrides":[]}],"transfers":[]}})";
    const auto parsed = read_map_root(text);
    REQUIRE(std::holds_alternative<std::shared_ptr<const map_root>>(parsed));
    const auto& root = *std::get<std::shared_ptr<const map_root>>(parsed);
    REQUIRE_FALSE(validate_prefab_document(root, {&closure, false}).has_value());
    sweep_document([&] { return validate_prefab_document(root, {&closure, false}); });
}
