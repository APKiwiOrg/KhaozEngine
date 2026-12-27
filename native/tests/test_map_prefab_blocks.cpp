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

TEST_SUITE_END();
