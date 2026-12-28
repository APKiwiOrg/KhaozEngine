#include "failing_allocations.hpp"
#include "worlddata/map/prefab_asset.hpp"
#include "worlddata/map/prefab_remap.hpp"
#include "worlddata/map/support_children.hpp"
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

constexpr std::string_view support_allocation_bytes = R"({"resourceSchema":"kemap/support-resource","payloadVersion":1,
        "surfaces":[{"id":"floor","frame":{"cellUnitMetres":{"numerator":1,"denominator":1},
        "heightUnitMetres":{"numerator":1,"denominator":100},"rowDirection":"PositiveZ","datum":"WorldY0"},
        "role":"SupportFloor","presencePolicy":"Native","paintTargetSurfaceId":null,"indoorSpan":null,"semanticSha256":""}],
        "patches":[{"key":{"surfaceId":"floor","slotX":"0","slotZ":"0"},"cellMinX":0,"cellMinZ":0,"width":1,"depth":1,
        "heights":"AAAAAAAAAAAAAAAAAAAAAA==","cells":"AQAAAAAAAAA=","presence":"AQAAAAAAAAA=","cornerDependencies":[],
        "edgeSubdivisions":[],"records":[]}],"references":[{"path":"/patches/0/key/surfaceId",
        "target":{"scope":"Local","kind":"Surface","id":"floor"}}]})";

template <typename Read> void check_product(Read read) {
    bool complete = false;
    bool clean = true;
    khaoz::test::fail_each_allocation([] {},
                                      [&] {
                                          const auto baseline = khaoz::test::live_bytes();
                                          const bool ran_out = [&] {
                                              const auto result = read();
                                              if (const auto* error = std::get_if<refusal>(&result))
                                                  return error->reason == refusal_reason::out_of_memory;
                                              const auto& product = *std::get<0>(result);
                                              if constexpr (requires { product.children(); })
                                                  complete = !product.children().empty();
                                              else
                                                  complete = !product.data().roofs.empty();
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

    check_reader(support_allocation_bytes, [](std::string_view input) {
        return read_support_payload({input, "allocation"}, payload_claim::detect);
    });
}

TEST_CASE("the world remap releases its draft at every allocation failure" *
          doctest::test_suite("map_prefab_remap_allocations")) {
    const prefab_child child{{"Placement", "child"},
                             prefab_placement{"child",
                                              "mesh",
                                              0,
                                              0,
                                              {},
                                              0,
                                              1,
                                              {"a retained allocation test tag"},
                                              prefab_placement_binding{"Surface", "floor", {}, {}, {}, {}},
                                              {},
                                              "part",
                                              {}},
                             {{0, 0, 0}, 0, 1},
                             {{"/value/supportBinding/surfaceId", {"Local", "Surface", "floor"}}},
                             "Placement"};
    const prefab_world_bindings world{
        nullptr, [](const void*, prefab_child_key key) noexcept -> std::optional<std::string_view> {
            return key.kind == "Surface" ? "bound surface for the allocation test"
                                         : "bound child for the allocation test";
        }};
    check_product([&] { return remap_prefab_child(child, world); });
}

TEST_CASE("a support split releases its draft at every allocation failure" *
          doctest::test_suite("map_prefab_remap_allocations")) {
    const auto payload = read_support_payload({support_allocation_bytes, "resource"});
    const auto* support = std::get_if<std::unique_ptr<const payload_file<support_payload>>>(&payload);
    REQUIRE(support != nullptr);
    check_product([&] { return split_support_children("placement", "resource", (*support)->data()); });
}

TEST_CASE("an asset remap releases mapped annotations at every allocation failure" *
          doctest::test_suite("map_prefab_remap_allocations")) {
    const prefab_asset asset{1, "asset", {}, {{"Local", "Placement", "roof"}}, {}, "source-pin"};
    const prefab_world_bindings world{nullptr,
                                      [](const void*, prefab_child_key) noexcept -> std::optional<std::string_view> {
                                          return "bound roof for the allocation test";
                                      }};
    check_product([&] { return remap_prefab_asset(asset, world); });
}
