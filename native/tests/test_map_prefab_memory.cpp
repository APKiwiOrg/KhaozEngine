#include "counted_allocations.hpp"
#include "failing_allocations.hpp"
#include "worlddata/map/building_intent.hpp"
#include "worlddata/map/map_root.hpp"
#include "worlddata/map/prefab_set.hpp"
#include "worlddata/map/resource_transforms.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstddef>
#include <memory>
#include <string>
#include <string_view>
#include <variant>

namespace {

using namespace khaoz::worlddata::map;
namespace counted = khaoz::test;

static_assert(sizeof(prefab_override) <= 512);
static_assert(sizeof(prefab_attachment_transfer) <= 512);
static_assert(sizeof(prefab_attachment_child) <= 512);
static_assert(sizeof(prefab_instance) <= 512);
static_assert(sizeof(prefab_marker) <= 512);
static_assert(sizeof(standalone_transform) <= 512);

// Each row charges its own input token. Each tree level can hold path and text scratch and the writer's
// current members. Nested patches share the patch reader's 128x ceiling on at most 6x escaped input bytes.
constexpr std::size_t heap_multiple = 4096;
constexpr std::size_t heap_fixed = 512U << 10U;

std::string zeros(std::size_t count) {
    std::string result;
    result.reserve(count * 2 + 1);
    result += '[';
    for (std::size_t index = 0; index < count; ++index) {
        if (index != 0)
            result += ',';
        result += '0';
    }
    result += ']';
    return result;
}

void check_peak(root_block_reader read, std::string_view path, std::string_view text) {
    const auto baseline = counted::live_bytes();
    counted::reset_peak_bytes();
    try {
        const auto block = read(json_value::document(text), path);
        FAIL_CHECK("invalid row was accepted");
    } catch (const refusal_error& failure) {
        CHECK(failure.detail.reason == refusal_reason::schema_malformed);
    }
    CHECK(counted::peak_bytes() - baseline <= heap_multiple * text.size() + heap_fixed);
    CHECK(counted::live_bytes() == baseline);
}

} // namespace

TEST_SUITE_BEGIN("map_prefab_allocations");

TEST_CASE("short invalid rows stay inside the prefab block heap bound") {
    constexpr std::size_t count = 16'384;
    const auto values = zeros(count);
    check_peak(&read_resource_transforms, "$.nativeResourceTransforms", values);
    check_peak(&read_building_intent, "$.buildingIntent",
               std::string(R"({"payloadVersion":1,"roofLinks":[],"roofGroups":[],"lights":[],"markers":)")
                   .append(values)
                   .append("}"));
    check_peak(&read_prefab_set, "$.prefabs",
               std::string(R"({"payloadVersion":1,"expansionVersion":1,"instances":[],"transfers":)")
                   .append(values)
                   .append("}"));
}

TEST_CASE("the root reports allocation failures through all three prefab blocks") {
    constexpr std::string_view bytes = R"({
        "formatVersion":9,"id":"allocation","terrain":{},"bounds":{"minX":0,"minZ":0,"maxX":64,"maxZ":64},
        "prefabs":{"payloadVersion":1,"expansionVersion":1,"instances":[],"transfers":[]},
        "buildingIntent":{"payloadVersion":1,"roofLinks":[],"roofGroups":[],"lights":[],"markers":[
            {"payloadVersion":1,"id":"a","name":"Marker","position":{"x":0,"y":0,"z":0},"yawRadians":0,
             "role":"role","enabled":true,"tags":[]}]},
        "nativeResourceTransforms":[{"kind":"Record","ownerId":"a",
             "transform":{"x":0,"y":0,"z":0,"yawRadians":0,"scale":1},"sourceDigest":"digest"}]
    })";
    bool complete = false;
    bool clean = true;
    counted::fail_each_allocation([] {},
                                  [&] {
                                      const auto baseline = counted::live_bytes();
                                      const bool reported = [&] {
                                          const auto result = read_map_root(bytes);
                                          if (const auto* error = std::get_if<refusal>(&result))
                                              return error->reason == refusal_reason::out_of_memory;
                                          const auto& root = *std::get<std::shared_ptr<const map_root>>(result);
                                          complete =
                                              root.resource_transforms() && root.building_intent() && root.prefabs();
                                          return false;
                                      }();
                                      clean &= counted::live_bytes() == baseline;
                                      return reported;
                                  });
    CHECK(complete);
    CHECK(clean);
}

TEST_SUITE_END();
