#include "counted_allocations.hpp"
#include "failing_allocations.hpp"
#include "worlddata/map/map_root.hpp"
#include "worlddata/map/numeric_ownership.hpp"
#include "worlddata/map/prefab_set.hpp"

#include <doctest/doctest.h>

#include <array>
#include <memory>
#include <optional>
#include <variant>

namespace {

using namespace khaoz::worlddata::map;
namespace counted = khaoz::test;

constexpr std::string_view rooted = R"({"formatVersion":9,"id":"memory","terrain":{},
    "bounds":{"minX":0,"minZ":0,"maxX":64,"maxZ":64},"numericIdHighWaterMark":"2",
    "prefabs":{"payloadVersion":1,"expansionVersion":1,"instances":[{"id":"source","resourceId":"model",
    "resourceSha256":"pin","transform":{"position":{"x":0,"y":0,"z":0},"yawRadians":0,"scale":1},
    "removed":true,"unpacked":true,"bindings":{"entries":[{"child":{"kind":"Placement","key":"p"},
    "worldId":"placed","numericId":"3","removed":false}]},"overrides":[]}],"transfers":[{"instanceId":"source",
    "binding":{"child":{"kind":"Placement","key":"p"},"worldId":"placed","numericId":"3","removed":false}}]}})";

std::shared_ptr<const map_root> fixture() {
    const auto root = read_map_root(rooted);
    REQUIRE(std::holds_alternative<std::shared_ptr<const map_root>>(root));
    return std::get<std::shared_ptr<const map_root>>(root);
}

bool exhausted(const numeric_ownership_result& result) {
    const auto* failure = std::get_if<refusal>(&result);
    return failure && failure->reason == refusal_reason::out_of_memory;
}

template <typename Run> void sweep(Run run) {
    bool clean = true;
    counted::fail_each_allocation([] {},
                                  [&] {
                                      const auto baseline = counted::live_bytes();
                                      const bool out = run();
                                      clean &= counted::live_bytes() == baseline;
                                      return out;
                                  });
    CHECK(clean);
}

} // namespace

TEST_CASE("each failed registry allocation releases its temporary indexes and refusal details" *
          doctest::test_suite("map_prefab_ownership_allocations")) {
    const auto root = fixture();
    constexpr std::array correct{prefab_identity_placement{"placed", 3}};
    constexpr std::array wrong{prefab_identity_placement{"placed", 4}};
    sweep([&] {
        const auto result = validate_prefab_identity(*root, correct);
        return result && result->reason == refusal_reason::out_of_memory;
    });
    sweep([&] {
        const auto result = validate_prefab_identity(*root, wrong);
        return result && result->reason == refusal_reason::out_of_memory;
    });
}

TEST_CASE("each failed numeric allocation drops the incomplete findings" *
          doctest::test_suite("map_prefab_ownership_allocations")) {
    const auto root = fixture();
    constexpr std::array placements{prefab_identity_placement{"placed", 3}, prefab_identity_placement{"other", 3}};
    sweep([&] { return exhausted(validate_numeric_ownership(*root, placements)); });
    sweep([&] { return exhausted(validate_numeric_ownership(&root->prefabs()->data(), -1, placements)); });
}
