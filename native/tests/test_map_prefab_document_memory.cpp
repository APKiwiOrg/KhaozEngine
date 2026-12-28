#include "counted_allocations.hpp"
#include "failing_allocations.hpp"
#include "worlddata/map/prefab_document_rules.hpp"

#include <doctest/doctest.h>

#include <string_view>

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
    bool clean = true;
    khaoz::test::fail_each_allocation([] {},
                                      [&] {
                                          const auto baseline = khaoz::test::live_bytes();
                                          bool exhausted = false;
                                          {
                                              const auto result = validate_prefab_document(root);
                                              if (result)
                                                  if (const auto* error = std::get_if<refusal>(&*result))
                                                      exhausted = error->reason == refusal_reason::out_of_memory;
                                          }
                                          clean &= khaoz::test::live_bytes() == baseline;
                                          return exhausted;
                                      });
    CHECK(clean);
}
