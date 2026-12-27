#include "counted_allocations.hpp"
#include "failing_allocations.hpp"
#include "worlddata/map/building_intent.hpp"
#include "worlddata/map/map_root.hpp"
#include "worlddata/map/patch_storage.hpp"
#include "worlddata/map/prefab_input.hpp"
#include "worlddata/map/prefab_set.hpp"
#include "worlddata/map/resource_transforms.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <cstddef>
#include <memory>
#include <string>
#include <string_view>
#include <variant>

namespace {

using namespace khaoz::worlddata::map;
namespace counted = khaoz::test;

static_assert(sizeof(patch_storage) <= 512);
static_assert(sizeof(prefab_override) <= 144);
static_assert(sizeof(prefab_child) <= 400);
static_assert(sizeof(prefab_attachment_transfer) <= 128);
static_assert(sizeof(prefab_attachment_child) <= 160);
static_assert(sizeof(prefab_instance) <= 192);
static_assert(sizeof(prefab_marker) <= 224);
static_assert(sizeof(standalone_transform) <= 96);

constexpr std::string_view patch = R"({"key":{"surfaceId":"floor","slotX":"0","slotZ":"0"},"cellMinX":0,"cellMinZ":0,
    "width":1,"depth":1,"heights":"AAAAAAAAAAAAAAAAAAAAAA==","cells":"AAAAAAAAAAA=","presence":"AAAAAAAAAAA=",
    "cornerDependencies":[],"edgeSubdivisions":[],"records":[]})";
constexpr std::string_view record =
    R"({"type":"space","id":"space","kind":0,"parent":null,"aliasOf":null,"domainTags":[],"walls":[],"portals":[],"links":[]})";

std::string full_set() {
    return std::string(R"({"payloadVersion":1,"expansionVersion":1,"instances":[{
        "id":"a","resourceId":"bundle","resourceSha256":"hash","transform":{"position":{"x":0,"y":0,"z":0},
        "yawRadians":0,"scale":1},"bindings":{"entries":[{"child":{"kind":"Placement","key":"p"},"worldId":"p",
        "numericId":"12","removed":false}]},"overrides":[
        {"type":"Replace","child":{"kind":"Surface","key":"floor"},"value":{"type":"Surface",
          "key":{"kind":"Surface","key":"floor"},"surface":{"id":"floor","frame":{
          "cellUnitMetres":{"numerator":1,"denominator":1},"heightUnitMetres":{"numerator":1,"denominator":1},
          "rowDirection":"PositiveZ","datum":"WorldY0"},"role":"SupportFloor","presencePolicy":"Native",
          "paintTargetSurfaceId":null,"indoorSpan":null,"semanticSha256":""},"patches":[)")
        .append(patch)
        .append(R"(]}},{"type":"Replace","child":{"kind":"Record","key":"space"},"value":{"type":"Record",
         "key":{"kind":"Record","key":"space"},"anchor":{"surfaceId":"floor","slotX":"0","slotZ":"0"},"value":)")
        .append(record)
        .append(R"(}},{"type":"Remove","child":{"kind":"Placement","key":"p"},"previous":{"type":"Add",
         "child":{"kind":"Placement","key":"p"},"value":{"type":"Placement","key":{"kind":"Placement","key":"p"},
         "value":{"id":"p","kind":"crate","x":0,"z":0,"yaw":0,"scale":1,"tags":[],"assetId":null}}}}]}],
         "transfers":[{"instanceId":"a","binding":{"child":{"kind":"Record","key":"space"},"worldId":"space",
         "numericId":null,"removed":false}}],
         "attachments":[{"placementId":"p","resourceId":"light","resourceSha256":"hash","kind":"Light",
         "children":[{"localChild":{"kind":"Light","key":"light"},"worldId":"light","anchor":null,
         "ownerLocalPose":{"x":0,"y":0,"z":0,"yawRadians":0,"scale":1},"sourceDigest":"digest"}]}]})");
}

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

void check_rejected_first_row(root_block_reader read, std::string_view path, std::string_view text) {
    const auto baseline = counted::live_bytes();
    counted::reset_peak_bytes();
    try {
        const auto block = read(json_value::document(text), path);
        FAIL_CHECK("invalid row was accepted");
    } catch (const refusal_error& failure) {
        CHECK(failure.detail.reason == refusal_reason::schema_malformed);
    }
    CHECK(counted::peak_bytes() - baseline < 32'768);
    CHECK(counted::live_bytes() == baseline);
}

} // namespace

TEST_SUITE_BEGIN("map_prefab_allocations");

TEST_CASE("a malformed first row never reserves storage for the remaining rows") {
    constexpr std::size_t count = 16'384;
    const auto values = zeros(count);
    check_rejected_first_row(&read_resource_transforms, "$.nativeResourceTransforms", values);
    check_rejected_first_row(&read_building_intent, "$.buildingIntent",
                             std::string(R"({"payloadVersion":1,"roofLinks":[],"roofGroups":[],"lights":[],"markers":)")
                                 .append(values)
                                 .append("}"));
    check_rejected_first_row(&read_prefab_set, "$.prefabs",
                             std::string(R"({"payloadVersion":1,"expansionVersion":1,"instances":[],"transfers":)")
                                 .append(values)
                                 .append("}"));
}

TEST_CASE("preflight allocations do not grow with the number of short items under a long name") {
    const auto allocations = [](std::size_t count) {
        auto bytes = std::string("{\"").append(8192, 'n').append("\":").append(zeros(count)).append("}");
        const auto before = counted::scalar_allocations();
        prefab_wire::preflight(json_value::document(bytes));
        return counted::scalar_allocations() - before;
    };
    CHECK(allocations(4096) <= allocations(16) + 4);
}

TEST_CASE("full prefab rows, nested overrides and embedded patch data stay inside the admission bound") {
    const auto bytes = full_set();
    const auto submitted = json_value::document(bytes);
    const auto n = submitted.compact_size();
    const auto direct = json_value::document(patch).compact_size();
    const auto envelope = json_value::document(record).compact_size() + 256;
    const auto patch_bytes = direct + envelope;
    const auto largest_patch = std::max(direct, envelope);
    constexpr std::int64_t patch_count = 2;
    const auto limit = 128 * n + 128 * patch_bytes + 96 * largest_patch + 8704 * patch_count + 131'072;
    const auto baseline = counted::live_bytes();
    counted::reset_peak_bytes();
    {
        const auto block = read_prefab_set(submitted, "$.prefabs");
        CHECK(block != nullptr);
    }
    CHECK(counted::peak_bytes() - baseline <= limit);
    CHECK(counted::live_bytes() == baseline);
}

TEST_CASE("counting written prefab bytes uses bounded scratch for one large escaped value") {
    auto bytes = full_set();
    constexpr std::string_view resource = "bundle";
    const auto at = bytes.find(resource);
    REQUIRE(at != std::string::npos);
    bytes.replace(at, resource.size(), 32'768, '<');
    const auto block = read_prefab_set(json_value::document(bytes), "$.prefabs");
    const auto& prefabs = static_cast<const prefab_set_block&>(*block);
    const auto baseline = counted::live_bytes();
    counted::reset_peak_bytes();
    try {
        prefabs.check_copy_size(0);
        FAIL_CHECK("the written prefab text exceeded the test budget");
    } catch (const refusal_error& failure) {
        CHECK(failure.detail.reason == refusal_reason::work_capacity_exceeded);
        CHECK(failure.detail.actual_byte_count() >= 6 * 32'768);
    }
    CHECK(counted::peak_bytes() - baseline < 65'536);
    CHECK(counted::live_bytes() == baseline);
}

TEST_CASE("the root reports each allocation failure while reading and cloning a full prefab set") {
    const auto bytes = std::string(R"({"formatVersion":9,"id":"allocation","terrain":{},
        "bounds":{"minX":0,"minZ":0,"maxX":64,"maxZ":64},"buildingIntent":{"payloadVersion":1,"roofLinks":[],
        "roofGroups":[],"lights":[],"markers":[]},"nativeResourceTransforms":[],"prefabs":)")
                           .append(full_set())
                           .append("}");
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
                                          const auto* digest = std::get_if<digest_refusal>(&root.native_digest());
                                          complete = root.resource_transforms() && root.building_intent() &&
                                                     root.prefabs() && digest != nullptr &&
                                                     digest->detail->reason == refusal_reason::schema_member_missing;
                                          return false;
                                      }();
                                      clean &= counted::live_bytes() == baseline;
                                      return reported;
                                  });
    CHECK(complete);
    CHECK(clean);
}

TEST_SUITE_END();
