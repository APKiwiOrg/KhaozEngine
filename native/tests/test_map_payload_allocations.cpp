#include "failing_allocations.hpp"
#include "worlddata/map/prefab_asset.hpp"
#include "worlddata/map/support_payload.hpp"
#include "worlddata/map/typed_payload.hpp"

#include <doctest/doctest.h>

#include <string>
#include <string_view>
#include <variant>

namespace {

using namespace khaoz::worlddata::map;

template <typename Read> void check_reader(std::string_view value, Read read) {
    bool complete = false;
    bool clean = true;
    khaoz::test::fail_each_allocation([] {},
                                      [&] {
                                          const auto baseline = khaoz::test::live_bytes();
                                          const bool ran_out = [&] {
                                              const auto result = read(value);
                                              if (const auto* error = std::get_if<refusal>(&result))
                                                  return error->reason == refusal_reason::out_of_memory;
                                              complete = !std::holds_alternative<opaque_payload>(result);
                                              return false;
                                          }();
                                          clean &= khaoz::test::live_bytes() == baseline;
                                          return ran_out;
                                      });
    CHECK(complete);
    CHECK(clean);
}

} // namespace

TEST_CASE("the building envelope releases its draft at every allocation failure" *
          doctest::test_suite("map_payload_allocations")) {
    constexpr std::string_view bytes = R"({"payloadVersion":1,"id":"allocation","children":[{"type":"Placement",
        "key":{"kind":"Placement","key":"child"},"value":{"id":"child","kind":"mesh","assetId":"leaf",
        "x":0,"z":0,"yaw":0,"scale":1,"tags":["a retained allocation test tag"]}}]})";
    check_reader(bytes, [](std::string_view input) { return read_prefab_asset({input, "allocation"}); });
}

TEST_CASE("the tagged lamp envelope releases its draft at every allocation failure" *
          doctest::test_suite("map_payload_allocations")) {
    constexpr std::string_view bytes = R"({"resourceSchem\u0061":"kemap\/light-resource","payloadVersion":1,
        "id":"allocation","owner":{"scope":"Local","kind":"Placement","id":"$owner"},"position":{"x":0,"y":1,"z":0},
        "colour":{"x":1,"y":1,"z":1},"intensity":2,"radius":4,"castShadows":true,
        "shadowExclusion":{"kind":"NearSphere","radius":0.25}})";
    check_reader(
        bytes, [](std::string_view input) { return read_light_payload({input, "allocation"}, payload_claim::detect); });
}

TEST_CASE("the tagged support envelope releases its patch and compiled ground at every allocation failure" *
          doctest::test_suite("map_payload_allocations")) {
    constexpr std::string_view bytes = R"({"resourceSchema":"kemap/support-resource","payloadVersion":1,
        "surfaces":[{"id":"floor","frame":{"cellUnitMetres":{"numerator":1,"denominator":1},
        "heightUnitMetres":{"numerator":1,"denominator":100},"rowDirection":"PositiveZ","datum":"WorldY0"},
        "role":"SupportFloor","presencePolicy":"Native","paintTargetSurfaceId":null,"indoorSpan":null,"semanticSha256":""}],
        "patches":[{"key":{"surfaceId":"floor","slotX":"0","slotZ":"0"},"cellMinX":0,"cellMinZ":0,"width":1,"depth":1,
        "heights":"AAAAAAAAAAAAAAAAAAAAAA==","cells":"AQAAAAAAAAA=","presence":"AQAAAAAAAAA=","cornerDependencies":[],
        "edgeSubdivisions":[],"records":[]}],"references":[{"path":"/patches/0/key/surfaceId",
        "target":{"scope":"Local","kind":"Surface","id":"floor"}}]})";
    check_reader(bytes, [](std::string_view input) {
        return read_support_payload({input, "allocation"}, payload_claim::detect);
    });
}
