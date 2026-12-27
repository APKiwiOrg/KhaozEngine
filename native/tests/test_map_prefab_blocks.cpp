#include "worlddata/map/building_intent.hpp"
#include "worlddata/map/map_root.hpp"
#include "worlddata/map/resource_transforms.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cmath>
#include <memory>
#include <ostream>
#include <string>
#include <string_view>
#include <variant>

namespace {

using namespace khaoz::worlddata::map;

std::string root_with(std::string_view member, std::string_view value) {
    return std::string(
               R"({"formatVersion":9,"id":"prefab-fixture","bounds":{"minX":0,"minZ":0,"maxX":64,"maxZ":64},"terrain":{},")")
        .append(member)
        .append("\":")
        .append(value)
        .append("}");
}

std::string written(const root_block& block) {
    const khaoz::fp::FpScope scope;
    std::string bytes;
    form_writer writer(scope, bytes, member_order::written);
    block.write(writer);
    return bytes;
}

} // namespace

TEST_SUITE_BEGIN("map_prefab_blocks");

TEST_CASE("standalone poses retain binary64 and authored order and write in stable kind and owner order") {
    constexpr std::string_view input =
        R"([{"kind":"Storey","ownerId":"b","transform":{"yawRadians":1.0,"z":9.000000000000002,"y":-0e1,"x":1,"scale":1e0},"sourceDigest":"first"},{"kind":"Record","ownerId":"z","transform":{"x":0,"y":0,"z":0,"yawRadians":0,"scale":2},"sourceDigest":"second"},{"kind":"Record","ownerId":"a","transform":{"x":0,"y":0,"z":0,"yawRadians":0,"scale":1},"sourceDigest":"third"},{"kind":"Record","ownerId":"a","transform":{"x":0,"y":0,"z":0,"yawRadians":0,"scale":1},"sourceDigest":"fourth"}])";
    constexpr std::string_view expected =
        R"([{"kind":"Record","ownerId":"a","transform":{"x":0,"y":0,"z":0,"yawRadians":0,"scale":1},"sourceDigest":"third"},{"kind":"Record","ownerId":"a","transform":{"x":0,"y":0,"z":0,"yawRadians":0,"scale":1},"sourceDigest":"fourth"},{"kind":"Record","ownerId":"z","transform":{"x":0,"y":0,"z":0,"yawRadians":0,"scale":2},"sourceDigest":"second"},{"kind":"Storey","ownerId":"b","transform":{"x":1,"y":-0,"z":9.000000000000002,"yawRadians":1,"scale":1},"sourceDigest":"first"}])";
    for (const auto form : {root_form::document, root_form::manifest}) {
        const auto read = read_map_root(root_with("nativeResourceTransforms", input), {form, {}});
        REQUIRE(std::holds_alternative<std::shared_ptr<const map_root>>(read));
        const auto& root = *std::get<std::shared_ptr<const map_root>>(read);
        const auto* transforms = root.resource_transforms();
        REQUIRE(transforms != nullptr);
        REQUIRE(transforms->rows().size() == 4);
        CHECK(transforms->rows().front().pose.z == 9.000000000000002);
        CHECK(std::signbit(transforms->rows().front().pose.y));
        CHECK(written(*transforms) == expected);
        CHECK(std::holds_alternative<std::string>(root.manifest_digest()));
        CHECK(std::holds_alternative<std::string>(root.native_digest()));
    }
}

TEST_CASE("standalone transform refusals keep the path of the reader that found them") {
    struct sample {
        std::string_view input;
        refusal_reason reason;
        std::string_view path;
    };
    constexpr std::array cases{
        sample{
            R"([{"kind":"Record","ownerId":"a","transform":{"X":0,"y":0,"z":0,"yawRadians":0,"scale":1},"sourceDigest":"x"}])",
            refusal_reason::schema_member_missing, "$.nativeResourceTransforms[0].transform.x"},
        sample{
            R"([{"kind":"record","ownerId":"a","transform":{"x":0,"y":0,"z":0,"yawRadians":0,"scale":1},"sourceDigest":"x"}])",
            refusal_reason::schema_enum_unsupported, ""},
        sample{
            R"([{"kind":"Record","ownerId":"a","transform":{"x":"0","y":0,"z":0,"yawRadians":0,"scale":1},"sourceDigest":"x"}])",
            refusal_reason::schema_malformed, "$[0].transform.x"},
        sample{
            R"([{"kind":"Record","ownerId":"a","transform":{"x":0,"y":0,"z":0,"yawRadians":0,"scale":1},"sourceDigest":"\ud800"}])",
            refusal_reason::schema_malformed, ""},
    };
    for (const auto& row : cases) {
        CAPTURE(row.input);
        const auto read = read_map_root(root_with("NativeResourceTransforms", row.input));
        REQUIRE(std::holds_alternative<refusal>(read));
        const auto& error = std::get<refusal>(read);
        CHECK(error.reason == row.reason);
        CHECK(error.has(refusal_field::field_path) == !row.path.empty());
        CHECK(error.field_path().view() == row.path);
    }
}

TEST_CASE("building intent retains authored rows and writes ordered references and marker payload members") {
    constexpr std::string_view input =
        R"({"storeys":[],"markers":[{"payloadVersion":2,"id":"z","name":"Marker","position":{"z":2,"y":-0,"x":1},"yawRadians":-0.0,"role":"role","enabled":false,"tags":["z","a"],"heightMode":"Support","supportBinding":{"searchAbove":8,"kind":"Space","spaceId":"s","referenceY":-0,"searchBelow":2}},{"payloadVersion":1,"id":"a","name":"Marker","position":{"x":0,"y":1,"z":2},"yawRadians":1,"role":"role","enabled":true,"tags":[]}],"roofGroups":[],"payloadVersion":1,"lights":[],"roofLinks":[],"roofs":[{"scope":"World","kind":"Surface","id":"a"},{"scope":"Local","kind":"Surface","id":"z"},{"scope":"Local","kind":"Record","id":"z"},{"scope":"Local","kind":"Record","id":"a"}]})";
    constexpr std::string_view expected =
        R"({"payloadVersion":1,"roofLinks":[],"roofGroups":[],"lights":[],"markers":[{"payloadVersion":1,"id":"a","name":"Marker","position":{"x":0,"y":1,"z":2},"yawRadians":1,"role":"role","enabled":true,"tags":[]},{"payloadVersion":2,"id":"z","name":"Marker","position":{"x":1,"y":-0,"z":2},"yawRadians":-0,"role":"role","enabled":false,"tags":["z","a"],"heightMode":"Support","supportBinding":{"kind":"Space","spaceId":"s","referenceY":-0,"searchBelow":2,"searchAbove":8}}],"roofs":[{"scope":"Local","kind":"Record","id":"a"},{"scope":"Local","kind":"Record","id":"z"},{"scope":"Local","kind":"Surface","id":"z"},{"scope":"World","kind":"Surface","id":"a"}]})";
    for (const auto form : {root_form::document, root_form::manifest}) {
        const auto read = read_map_root(root_with("buildingIntent", input), {form, {}});
        REQUIRE(std::holds_alternative<std::shared_ptr<const map_root>>(read));
        const auto& root = *std::get<std::shared_ptr<const map_root>>(read);
        const auto* intent = root.building_intent();
        REQUIRE(intent != nullptr);
        REQUIRE(intent->data().markers.size() == 2);
        CHECK(intent->data().markers.front().id == "z");
        CHECK(intent->data().markers.front().support_binding->id == "s");
        CHECK(written(*intent) == expected);
    }
}

TEST_CASE("marker binding refusal is rooted at the converted binding") {
    constexpr std::string_view input =
        R"({"payloadVersion":1,"roofLinks":[],"roofGroups":[],"lights":[],"markers":[{"payloadVersion":2,"id":"a","name":"Marker","position":{"x":0,"y":0,"z":0},"yawRadians":0,"role":"role","enabled":true,"tags":[],"heightMode":"Support","supportBinding":{"kind":"surface","surfaceId":"floor"}}]})";
    const auto read = read_map_root(root_with("buildingIntent", input));
    REQUIRE(std::holds_alternative<refusal>(read));
    const auto& error = std::get<refusal>(read);
    CHECK(error.reason == refusal_reason::schema_enum_unsupported);
    CHECK(error.enum_type().view() == "MapSupportBindingKind");
    CHECK(error.field_path().view() == "$.kind");
    CHECK(error.actual_text().view() == "surface");
}

TEST_SUITE_END();
