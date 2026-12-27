#include "map_prefab_cases.hpp"
#include "map_root_trace.hpp"
#include "worlddata/common/sha256.hpp"
#include "worlddata/map/building_intent.hpp"
#include "worlddata/map/map_root.hpp"
#include "worlddata/map/prefab_set.hpp"
#include "worlddata/map/resource_transforms.hpp"
#include "worlddata/map/root_surfaces.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cmath>
#include <cstdlib>
#include <filesystem>
#include <fstream>
#include <memory>
#include <ostream>
#include <span>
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

std::string block_digest(const root_block* block) {
    if (block == nullptr)
        return "-";
    const auto bytes = written(*block);
    return hex_text(khaoz::worlddata::sha256(std::as_bytes(std::span(bytes))));
}

std::string answer(std::string_view bytes, root_form form) {
    const auto read = read_map_root(bytes, {form, {}});
    if (const auto* error = std::get_if<refusal>(&read))
        return map_root_trace::refusal_row(*error);
    const auto& root = **std::get_if<std::shared_ptr<const map_root>>(&read);
    const auto digest = [](const root_digest& value) {
        const auto* hex = std::get_if<std::string>(&value);
        return hex == nullptr ? std::string("-") : *hex;
    };
    auto result = std::string("D|")
                      .append(block_digest(root.prefabs()))
                      .append("|")
                      .append(block_digest(root.building_intent()))
                      .append("|")
                      .append(block_digest(root.resource_transforms()));
    if (const auto* failure = std::get_if<digest_refusal>(&root.native_digest())) {
        const auto* manifest_failure = std::get_if<digest_refusal>(&root.manifest_digest());
        REQUIRE(manifest_failure != nullptr);
        REQUIRE(manifest_failure->detail == failure->detail);
        return result.append("|digest-refused|").append(map_root_trace::refusal_row(*failure->detail));
    }
    return result.append("|").append(digest(root.manifest_digest())).append("|").append(digest(root.native_digest()));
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
            refusal_reason::schema_malformed, "$[0].transform.X"},
        sample{
            R"([{"kind":"record","ownerId":"a","transform":{"x":0,"y":0,"z":0,"yawRadians":0,"scale":1},"sourceDigest":"x"}])",
            refusal_reason::schema_enum_unsupported, "$[0].kind"},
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
        const auto& binding = intent->data().markers.front().support_binding;
        REQUIRE(binding.has_value());
        if (binding)
            CHECK(binding->id == "s");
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

TEST_CASE("a prefab child without an authored transform retains the identity") {
    constexpr std::string_view bytes = R"({"payloadVersion":1,"expansionVersion":1,"instances":[
        {"id":"a","resourceId":"asset","resourceSha256":"digest","transform":{"position":{"x":0,"y":0,"z":0},
         "yawRadians":0,"scale":1},"bindings":{"entries":[]},"overrides":[
           {"type":"Add","child":{"kind":"Storey","key":"a"},"value":{"type":"Storey",
            "key":{"kind":"Storey","key":"a"},"name":"Storey"}}]}],"transfers":[]})";
    const auto read = read_map_root(root_with("prefabs", bytes));
    REQUIRE(std::holds_alternative<std::shared_ptr<const map_root>>(read));
    const auto& root = *std::get<std::shared_ptr<const map_root>>(read);
    REQUIRE(root.prefabs() != nullptr);
    const auto& rows = root.prefabs()->data().instances;
    REQUIRE(rows.size() == 1);
    REQUIRE(rows.front().overrides.size() == 1);
    const auto& child = *std::get<prefab_add_override>(rows.front().overrides.front().value).value;
    CHECK(child.local_transform.scale == 1.0F);
    CHECK(child.local_transform.yaw_radians == 0.0F);
    CHECK(child.local_transform.position.x == 0.0F);
    CHECK(child.local_transform.position.y == 0.0F);
    CHECK(child.local_transform.position.z == 0.0F);
    CHECK(child.references.empty());
}

TEST_CASE("prefab copy size measures written defaults and embedded raw patches at its boundary") {
    std::ifstream fixture("fixtures/map/prefab-copy-size.tsv");
    std::string bytes;
    REQUIRE(static_cast<bool>(std::getline(fixture, bytes)));
    const auto value = json_value::document(bytes);
    const auto block = read_prefab_set(value, "$.prefabs");
    const auto& prefabs = static_cast<const prefab_set_block&>(*block);
    const auto expected = static_cast<std::int64_t>(written(prefabs).size());
    CHECK(expected > value.compact_size());
    CHECK_NOTHROW(prefabs.check_copy_size(expected));
    try {
        prefabs.check_copy_size(expected - 1);
        FAIL_CHECK("prefab copy grew past the limit");
    } catch (const refusal_error& error) {
        CHECK(error.detail.reason == refusal_reason::work_capacity_exceeded);
        CHECK(error.detail.budget().view() == "PayloadBytes");
        CHECK(error.detail.field_path().view() == "ByteLength");
        CHECK(error.detail.actual_byte_count() == expected);
        CHECK(error.detail.limit() == expected - 1);
    }
}

TEST_CASE("prefab blocks and both root digests match the managed answers") {
    std::ifstream answers("fixtures/map/prefab-answers.tsv");
    REQUIRE(answers.is_open());
    std::size_t cases = 0;
    for (const auto file : {"fixtures/map/prefab-roots.tsv", "fixtures/map/prefab-directed.tsv"}) {
        std::ifstream roots(file);
        REQUIRE(roots.is_open());
        for (std::string line; std::getline(roots, line);) {
            const auto tab = line.find('\t');
            REQUIRE(tab != std::string::npos);
            const auto name = line.substr(0, tab);
            const std::string_view input(line.data() + tab + 1, line.size() - tab - 1);
            for (const auto form : {root_form::document, root_form::manifest}) {
                std::string expected;
                REQUIRE(static_cast<bool>(std::getline(answers, expected)));
                if (expected.ends_with('\r'))
                    expected.pop_back();
                const std::string label = form == root_form::manifest ? "manifest" : "document";
                CAPTURE(name);
                CAPTURE(label);
                const auto actual =
                    std::string(name).append("\t").append(label).append("\t").append(answer(input, form));
                CHECK(actual == expected);
                ++cases;
            }
        }
    }
    CHECK(cases > 0);
    CHECK(answers.peek() == std::char_traits<char>::eof());
}

TEST_CASE("seeded prefab blocks match managed root reads") {
    const auto roots = map_prefab_cases::bases();
    REQUIRE(roots.size() > 4);
    std::ifstream groups("fixtures/map/prefab-groups.tsv");
    std::ifstream rows("fixtures/map/prefab-rows.tsv");
    REQUIRE(groups.is_open());
    REQUIRE(rows.is_open());
    for (const auto form : {root_form::document, root_form::manifest}) {
        for (const std::string_view kind : {"valid", "member", "byte"}) {
            const auto label = form == root_form::manifest ? "manifest" : "document";
            const auto group = std::string(label).append("/").append(kind);
            CAPTURE(group);
            const std::uint32_t count = kind == "member" ? 2000 : 1000;
            std::uint32_t accepted = 0;
            std::string all;
            for (std::uint32_t i = 0; i < count; ++i) {
                constexpr std::uint32_t interval = 10;
                const auto slot = i % interval;
                const auto base = slot < 4 ? slot + 1 : 0;
                const auto basis = base == 4 ? base + i / interval % (roots.size() - base) : base;
                const auto input = map_prefab_cases::input(roots[basis], kind, i);
                const auto result = answer(input, form);
                if (result.starts_with("D|"))
                    ++accepted;
                const auto line = std::to_string(i) + '\t' + result;
                all.append(line).push_back('\n');
                if (i % 37 == 0) {
                    std::string expected;
                    REQUIRE(static_cast<bool>(std::getline(rows, expected)));
                    if (expected.ends_with('\r'))
                        expected.pop_back();
                    CAPTURE(i);
                    const auto actual = std::string(group).append("\t").append(line);
                    CHECK(actual == expected);
                }
            }
            if (const char* trace = std::getenv("KE_MAP_PREFAB_TRACE")) {
                std::ofstream dump(std::filesystem::path(trace) /
                                   (std::string(label) + "-" + std::string(kind) + ".native"));
                dump << all;
            }
            const auto hash = hex_text(khaoz::worlddata::sha256(std::as_bytes(std::span(all))));
            std::string expected;
            REQUIRE(static_cast<bool>(std::getline(groups, expected)));
            if (expected.ends_with('\r'))
                expected.pop_back();
            const auto actual = std::string(group)
                                    .append("\t")
                                    .append(std::to_string(count))
                                    .append("\t")
                                    .append(std::to_string(accepted))
                                    .append("\t")
                                    .append(hash);
            CHECK(actual == expected);
        }
    }
    CHECK(groups.peek() == std::char_traits<char>::eof());
    CHECK(rows.peek() == std::char_traits<char>::eof());
}

TEST_SUITE_END();
