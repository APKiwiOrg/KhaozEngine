#include "gltf_test_json.hpp"
#include "render/gltf/limits.hpp"
#include "render/gltf/materials.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <optional>
#include <string>
#include <string_view>
#include <type_traits>
#include <vector>

namespace {

using namespace khaoz::test::gltf;

// A copy would point into the data uris of the original.
static_assert(!std::is_copy_constructible_v<loaded_document> && !std::is_copy_assignable_v<loaded_document>);
static_assert(std::is_move_constructible_v<loaded_document> && std::is_move_assignable_v<loaded_document>);

constexpr std::uint64_t mebibyte = limits::mebibyte;
constexpr std::uint64_t most_u32 = 4294967295;

struct text_rule {
    const char* name;
    std::string_view from;
    std::string_view to;
    refusal expected;
};

constexpr refusal refusal_at(refusal_reason reason, gltf_table table, std::uint32_t index = 0, std::uint64_t found = 0,
                             std::uint64_t bound = 0) {
    return {reason, table, index, found, bound};
}

// Kinds of a JSON value as the shared reader numbers them.
constexpr std::uint64_t missing_kind = 0;
constexpr std::uint64_t number_kind = 3;
constexpr std::uint64_t string_kind = 4;
constexpr std::uint64_t array_kind = 5;
constexpr std::uint64_t object_kind = 6;

constexpr auto json = gltf_table::json;
constexpr auto nodes = gltf_table::nodes;
constexpr auto accessors = gltf_table::accessors;
constexpr auto samplers = gltf_table::samplers;
constexpr auto materials = gltf_table::materials;
constexpr auto images = gltf_table::images;
constexpr auto views = gltf_table::buffer_views;
constexpr auto buffers = gltf_table::buffers;
constexpr auto primitives = gltf_table::primitives;
constexpr auto animations = gltf_table::animations;

constexpr std::array<text_rule, 62> text_rules{{
    {"a second comma", R"("scene":0,)", R"("scene":0,,)", refusal_at(refusal_reason::json_invalid, json)},
    {"a trailing comma", R"([0.1,0,0])", R"([0.1,0,0,])", refusal_at(refusal_reason::json_invalid, json)},
    {"a comment", R"("scene":0,)", R"("scene":0,/* */)", refusal_at(refusal_reason::json_invalid, json)},
    {"bytes that are not UTF-8", R"("name":"root")", "\"name\":\"r\xC3\"",
     refusal_at(refusal_reason::json_invalid_text, json)},
    {"a lone surrogate", R"("name":"root")", R"("name":"\ud800")", refusal_at(refusal_reason::json_invalid_text, json)},
    {"a member twice", R"("name":"root",)", R"("name":"root","name":"x",)",
     refusal_at(refusal_reason::json_duplicate_member, json, 0, 1)},
    {"a member twice in extras, once escaped", R"("asset":{"version":"2.0"})",
     R"("asset":{"version":"2.0","extras":{"a":1,"\u0061":2}})",
     refusal_at(refusal_reason::json_duplicate_member, json, 0, 1)},
    {"a number written as text", R"("count":3,"type":"SCALAR")", R"("count":"3","type":"SCALAR")",
     refusal_at(refusal_reason::json_wrong_type, accessors, 1, string_kind, number_kind)},
    {"an entry that is no object", R"([{"wrapS":33071}])", R"([1])",
     refusal_at(refusal_reason::json_wrong_type, samplers, 0, number_kind, object_kind)},
    {"a table that is no array", R"([{"wrapS":33071}])", R"({})",
     refusal_at(refusal_reason::json_wrong_type, samplers, 0, object_kind, array_kind)},
    {"no asset", R"("asset":{"version":"2.0"},)", "",
     refusal_at(refusal_reason::json_wrong_type, json, 0, missing_kind, object_kind)},
    {"no version", R"({"version":"2.0"})", R"({})",
     refusal_at(refusal_reason::json_wrong_type, json, 0, missing_kind, string_kind)},
    {"no component type", R"("componentType":5123,)", "",
     refusal_at(refusal_reason::json_wrong_type, accessors, 1, missing_kind, number_kind)},
    {"a fraction for a count", R"("count":3,"type":"SCALAR")", R"("count":3.0,"type":"SCALAR")",
     refusal_at(refusal_reason::json_not_an_integer, accessors, 1)},
    {"an exponent for an integer", "33071", "1e3", refusal_at(refusal_reason::json_not_an_integer, samplers)},
    {"a negative index", R"("mesh":0)", R"("mesh":-1)", refusal_at(refusal_reason::json_not_an_integer, nodes, 1)},
    {"an integer past 32 bits", "33071", "4294967296",
     refusal_at(refusal_reason::number_over_32_bits, samplers, 0, most_u32 + 1, most_u32)},
    {"a float past every float", "[0.1,0,0]", "[1e39,0,0]", refusal_at(refusal_reason::json_number_not_finite, nodes)},
    {"a factor past every double", R"("alphaCutoff":0.3)", R"("alphaCutoff":1e400)",
     refusal_at(refusal_reason::json_number_not_finite, materials)},
    {"two numbers for a translation", "[0.1,0,0]", "[0.1,0]",
     refusal_at(refusal_reason::json_array_length, nodes, 0, 2, 3)},
    {"an empty array", R"("joints":[0,1])", R"("joints":[])",
     refusal_at(refusal_reason::json_array_length, gltf_table::skins, 0, 0, 1)},
    {"an unknown component type", "5123", "5124", refusal_at(refusal_reason::json_unknown_value, accessors, 1, 5124)},
    {"an unknown element type", R"("VEC3")", R"("VEC5")", refusal_at(refusal_reason::json_unknown_value, accessors)},
    {"an unknown alpha mode", R"("mask")", R"("fade")", refusal_at(refusal_reason::json_unknown_value, materials)},
    {"an unknown animated path", R"("path":"translation")", R"("path":"morph")",
     refusal_at(refusal_reason::json_unknown_value, animations)},
    {"an unknown view target", R"("byteLength":36})", R"("byteLength":36,"target":34961})",
     refusal_at(refusal_reason::json_unknown_value, views, 0, 34961)},
    {"a stride of zero", R"("byteLength":36})", R"("byteLength":36,"byteStride":0})",
     refusal_at(refusal_reason::view_stride_invalid, views, 0, 0, 252)},
    {"version 1", R"("version":"2.0")", R"("version":"1.0")",
     refusal_at(refusal_reason::asset_version_unsupported, json, 0, 1, 2)},
    {"a version of one number", R"("version":"2.0")", R"("version":"2")",
     refusal_at(refusal_reason::asset_version_unsupported, json, 0, 2, 2)},
    {"an unknown required extension", R"("scene":0,)",
     R"("scene":0,"extensionsRequired":["KHR_materials_emissive_strength","KHR_draco_mesh_compression"],)",
     refusal_at(refusal_reason::required_extension_unknown, json, 0, 1)},
    {"an extension that is not listed", R"(["KHR_materials_emissive_strength"])", R"(["KHR_materials_unlit"])",
     refusal_at(refusal_reason::extension_not_listed, json)},
    {"an unlisted extension on a node", R"("mesh":0)",
     R"("mesh":0,"extensions":{"KHR_materials_emissive_strength":{},"EXT_other":{}})",
     refusal_at(refusal_reason::extension_not_listed, json, 0, 1)},
    {"primitives with different morph targets", R"("material":0}])",
     R"("material":0},{"attributes":{"POSITION":0},"targets":[{"POSITION":0}]}])",
     refusal_at(refusal_reason::mesh_morph_targets_differ, primitives, 1, 1, 0)},
    {"a morph weight without a target", R"("name":"tri",)", R"("name":"tri","weights":[1],)",
     refusal_at(refusal_reason::mesh_morph_weights_count, gltf_table::meshes, 0, 1, 0)},
    {"an empty buffer", R"("byteLength":44})", R"("byteLength":0})", refusal_at(refusal_reason::buffer_empty, buffers)},
    {"a buffer longer than its bytes", R"("byteLength":44})", R"("byteLength":48})",
     refusal_at(refusal_reason::buffer_too_short, buffers, 0, 44, 48)},
    {"a data uri of another type", "data:image/png;", "data:image/gif;",
     refusal_at(refusal_reason::data_uri_unsupported, images, 1)},
    {"a letter outside base64",
     "iVBORw0=", "iVB*Rw0=", refusal_at(refusal_reason::data_uri_invalid_base64, images, 1, 3)},
    {"base64 cut short", "iVBORw0=", "iVBORw0", refusal_at(refusal_reason::data_uri_invalid_base64, images, 1, 7, 4)},
    {"a rooted path", "../textures/wood%20a.png", "%2Fetc/passwd",
     refusal_at(refusal_reason::external_path_rooted, images)},
    {"a drive", "../textures/wood%20a.png", "C%3A/x.png", refusal_at(refusal_reason::external_path_character, images)},
    {"a backslash", "../textures/wood%20a.png", "..%5Cx.png",
     refusal_at(refusal_reason::external_path_character, images)},
    {"a control character", "../textures/wood%20a.png", "x%00.png",
     refusal_at(refusal_reason::external_path_character, images)},
    {"a path to a folder", "../textures/wood%20a.png", "textures/..",
     refusal_at(refusal_reason::external_path_names_no_file, images)},
    {"a view of a buffer that is not there", R"("buffer":0,"byteLength":36)", R"("buffer":1,"byteLength":36)",
     refusal_at(refusal_reason::index_out_of_range, views, 0, 1, 1)},
    {"an accessor that is not there", R"("indices":1)", R"("indices":2)",
     refusal_at(refusal_reason::index_out_of_range, primitives, 0, 2, 2)},
    {"a material that is not there", R"("material":0)", R"("material":1)",
     refusal_at(refusal_reason::index_out_of_range, primitives, 0, 1, 1)},
    {"an image that is not there", R"("source":0,)", R"("source":2,)",
     refusal_at(refusal_reason::index_out_of_range, gltf_table::textures, 0, 2, 2)},
    {"a child that is not there", R"("children":[1])", R"("children":[2])",
     refusal_at(refusal_reason::index_out_of_range, nodes, 0, 2, 2)},
    {"a scene that is not there", R"("scene":0,)", R"("scene":1,)",
     refusal_at(refusal_reason::index_out_of_range, gltf_table::scenes, 0, 1, 1)},
    {"a sampler of another animation", R"("channels":[{)", R"("channels":[{"sampler":1,)",
     refusal_at(refusal_reason::index_out_of_range, animations, 0, 1, 1)},
    {"a camera that is not there", R"("mesh":0)", R"("mesh":0,"camera":0)",
     refusal_at(refusal_reason::index_out_of_range, nodes, 1, 0, 0)},
    {"a value past its declared maximum", R"("max":[1,1,0])", R"("max":[1,0.5,0])",
     refusal_at(refusal_reason::accessor_value_outside_bounds, accessors, 0, 2)},
    {"a tree with a cycle", R"({"mesh":0})", R"({"mesh":0,"children":[0]})",
     refusal_at(refusal_reason::node_cycle, nodes)},
    {"a primitive without attributes", R"({"POSITION":0},"indices":1)", R"({},"indices":1)",
     refusal_at(refusal_reason::primitive_attributes_empty, primitives)},
    {"an empty morph target", R"("material":0}])", R"("material":0,"targets":[{"POSITION":0},{}]}])",
     refusal_at(refusal_reason::morph_target_empty, primitives, 0, 1)},
    {"a base colour past one", R"("metallicFactor":0.1)", R"("metallicFactor":0.1,"baseColorFactor":[1,1,1.5,1])",
     refusal_at(refusal_reason::material_value_out_of_range, materials, 0, 2)},
    {"a base colour below zero", R"("metallicFactor":0.1)", R"("metallicFactor":0.1,"baseColorFactor":[1,1,1,-0.5])",
     refusal_at(refusal_reason::material_value_out_of_range, materials, 0, 3)},
    {"a metallic factor that only a double sees past one", R"("metallicFactor":0.1)",
     R"("metallicFactor":1.0000000000000002)",
     refusal_at(refusal_reason::material_value_out_of_range, materials, 0, 4)},
    {"a metallic factor that only a double sees below zero", R"("metallicFactor":0.1)", R"("metallicFactor":-1e-300)",
     refusal_at(refusal_reason::material_value_out_of_range, materials, 0, 4)},
    {"a negative emissive strength", R"("emissiveStrength":2.5)", R"("emissiveStrength":-0.5)",
     refusal_at(refusal_reason::material_value_out_of_range, materials, 0, 5)},
    {"a second animation with a wrong sampler", R"("path":"translation"}}]}])",
     R"("path":"translation"}}]},{"samplers":[{"input":1,"output":0},{"input":1,"output":0,"interpolation":"CUBICSPLINE"}],"channels":[{"target":{"node":1,"path":"translation"}}]}])",
     refusal_at(refusal_reason::animation_output_count, gltf_table::animation_samplers, 2, 3, 9)},
}};

std::string repeated(std::string_view part, std::size_t times) {
    std::string result;
    result.reserve(part.size() * times);
    for (std::size_t index = 0; index < times; ++index)
        result += part;
    return result;
}

std::string base64_of(std::span<const std::byte> bytes) {
    constexpr std::string_view alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    std::string result;
    for (std::size_t index = 0; index < bytes.size(); index += 3) {
        std::uint32_t group = 0;
        for (std::size_t part = 0; part < 3; ++part) {
            const std::size_t where = index + part;
            group = (group << 8U) | (where < bytes.size() ? std::to_integer<std::uint32_t>(bytes[where]) : 0U);
        }
        for (std::size_t part = 0; part < 4; ++part) {
            const bool padding = index + part > bytes.size();
            result += padding ? '=' : alphabet[(group >> (18U - 6U * part)) & 0x3FU];
        }
    }
    return result;
}

std::optional<refusal> refusal_of_text(const std::string& text) {
    return refusal_of_model(model_file(text, triangle_bytes()));
}

} // namespace

TEST_SUITE("RenderGltfDocument") {
    TEST_CASE("ADocumentGivesItsTablesNumbersAndRequests") {
        // Just above the middle of two floats: once rounded it goes up, through a double it stays at one.
        const std::string twice = "1.00000005960464477539062500000001";
        // The same above the middle of 0.5 and the next float, inside the range of a factor.
        const std::string half = "0.500000029802322387695312500001";
        std::string text = with(triangle_json(), "[0.1,0,0]", "[" + twice + ",0,0]");
        text = with(text, R"("metallicFactor":0.1)", R"("metallicFactor":)" + half);
        const auto file = model_file(text, triangle_bytes());
        work_count work;
        opened_document opened = open_document(file, file_access::files, work);
        REQUIRE(opened.requests.size() == 1);
        CHECK(opened.requests[0].path == "../textures/wood a.png");
        CHECK(opened.requests[0].levels_up == 1);
        CHECK(opened.requests[0].table == images);

        const std::array<std::byte, 4> jpeg{std::byte{0xFF}, std::byte{0xD8}, std::byte{0xFF}, std::byte{0xE0}};
        const std::array<std::span<const std::byte>, 1> files{jpeg};
        const loaded_document loaded = load_document(std::move(opened), files, work);
        const document_tables& tables = loaded.tables;
        CHECK(tables.buffers.size() == 1);
        CHECK(tables.views.size() == 2);
        CHECK(tables.accessors.size() == 2);
        CHECK(tables.meshes.size() == 1);
        CHECK(tables.meshes[0].name == "tri");
        CHECK(tables.nodes[0].name == "root");
        CHECK(present_value(tables.nodes[0].translation)[0] == std::nextafter(1.0F, 2.0F));
        CHECK(tables.default_scene == 0U);
        CHECK(tables.skins[0].joints.size() == 2);
        CHECK(tables.animations[0].channels[0].property == animated_property::translation);
        CHECK(tables.animation_samplers[0].mode == interpolation::linear);
        const material_row& wood = tables.materials[0];
        CHECK(wood.name == "wood");
        CHECK(wood.metallic_factor == 0.5F); // read through a double, as the loader of today
        CHECK(wood.roughness_factor == 1.0F);
        CHECK(wood.emissive_factor == std::array<float, 3>{0.1F, 0.2F, 0.3F});
        CHECK(wood.emissive_strength == 2.5F);
        CHECK(wood.alpha == alpha_mode::mask);
        CHECK(wood.alpha_cutoff == 0.3F);
        CHECK(wood.extended);
        CHECK(tables.samplers[0].wrap_s == 33071);
        CHECK(tables.samplers[0].wrap_t == 10497);
        CHECK(loaded.content.images == std::vector<image_kind>{image_kind::jpeg, image_kind::png});
        CHECK(loaded.images[0].size() == 4);
        CHECK(loaded.images[1].size() == 5);
    }

    TEST_CASE("EveryRuleOfTheTextRefusesWithItsOwnReason") {
        CHECK_FALSE(refusal_of_text(triangle_json()));
        for (const text_rule& each : text_rules) {
            INFO(std::string_view{each.name});
            CHECK_REFUSAL(refusal_of_text(with(triangle_json(), each.from, each.to)), each.expected);
        }
    }

    TEST_CASE("AUriWinsOverTheViewOfItsImageWhichIsStillChecked") {
        const auto viewed = [](std::string_view target) {
            const std::string text = with(triangle_json(), R"("byteLength":6}])",
                                          R"("byteLength":6},{"buffer":0,"byteLength":4)" + std::string{target} + "}]");
            return with(text, R"({"uri":"../textures)", R"({"bufferView":2,"mimeType":"image/png","uri":"../textures)");
        };
        for (const std::string_view target : {R"(,"target":34962)", R"(,"target":34963)"}) {
            INFO(target);
            CHECK(refusal_of_text(viewed(target)) == refusal_at(refusal_reason::image_view_target, images));
        }
        const auto file = model_file(viewed(""), triangle_bytes());
        work_count work;
        opened_document opened = open_document(file, file_access::files, work);
        const std::array<std::byte, 5> jpeg{std::byte{0xFF}, std::byte{0xD8}, std::byte{0xFF}, std::byte{0xE0}};
        const std::array<std::span<const std::byte>, 1> files{jpeg};
        const loaded_document loaded = load_document(std::move(opened), files, work);
        CHECK(loaded.content.images[0] == image_kind::jpeg);
        CHECK(loaded.images[0].size() == jpeg.size());
    }

    TEST_CASE("TheTextStopsAtItsDepthStringAndTableLimits") {
        const auto nested = [](std::size_t arrays) {
            return with(triangle_json(), R"("scene":0,)",
                        R"("scene":0,"extras":)" + repeated("[", arrays) + repeated("]", arrays) + ",");
        };
        CHECK_FALSE(refusal_of_text(nested(63)));
        CHECK(refusal_of_text(nested(64)) == refusal_at(refusal_reason::json_too_deep, json, 0, 65, 64));

        const auto named = [](std::size_t length) {
            return with(triangle_json(), R"("name":"wood")", R"("name":")" + std::string(length, 'a') + "\"");
        };
        CHECK_FALSE(refusal_of_text(named(4096)));
        CHECK(refusal_of_text(named(4097)) == refusal_at(refusal_reason::string_too_long, materials, 0, 4097, 4096));

        const auto listed = [](std::size_t length) {
            return with(triangle_json(), R"("extensionsUsed":[)",
                        R"("extensionsUsed":[")" + std::string(length, 'a') + "\",");
        };
        CHECK_FALSE(refusal_of_text(listed(4096)));
        CHECK(refusal_of_text(listed(4097)) == refusal_at(refusal_reason::string_too_long, json, 0, 4097, 4096));

        const auto sampled = [](std::size_t count) {
            return with(triangle_json(), R"([{"wrapS":33071}])", "[{}" + repeated(",{}", count - 1) + "]");
        };
        CHECK_FALSE(refusal_of_text(sampled(65536)));
        CHECK(refusal_of_text(sampled(65537)) == refusal_at(refusal_reason::table_too_long, samplers, 0, 65537, 65536));

        const auto animated = [](std::size_t second) {
            const std::string sampler = R"({"input":1,"output":0})";
            const auto list = [&](std::size_t count) {
                return "{\"samplers\":[" + sampler + repeated("," + sampler, count - 1) + "]";
            };
            return with(triangle_json(), "{\"samplers\":[" + sampler + "]", list(32768) + "}," + list(second));
        };
        CHECK_FALSE(refusal_of_text(animated(32768)));
        CHECK(refusal_of_text(animated(32769)) ==
              refusal_at(refusal_reason::table_too_long, gltf_table::animation_samplers, 65536, 65537, 65536));

        const auto with_primitives = [](std::size_t extra) {
            return with(triangle_json(), R"("material":0}])",
                        R"("material":0})" + repeated(R"(,{"attributes":{"POSITION":0}})", extra) + "]");
        };
        CHECK_FALSE(refusal_of_text(with_primitives(65535)));
        CHECK(refusal_of_text(with_primitives(65536)) ==
              refusal_at(refusal_reason::too_many_primitives, primitives, 65536, 65537, 65536));

        const auto with_attributes = [](int count) {
            std::string attributes = R"({"POSITION":0)";
            for (int index = 1; index < count; ++index)
                attributes += ",\"_" + std::to_string(index) + "\":0";
            return with(triangle_json(), R"({"POSITION":0},"indices":1)", attributes + R"(},"indices":1)");
        };
        CHECK_FALSE(refusal_of_text(with_attributes(64)));
        CHECK(refusal_of_text(with_attributes(65)) ==
              refusal_at(refusal_reason::too_many_attributes, primitives, 0, 65, 64));
    }

    TEST_CASE("BuffersComeFromTheChunkADataUriOrAFile") {
        const auto bytes = triangle_bytes();
        const std::string by_uri =
            with(triangle_json(), R"({"byteLength":44})",
                 R"({"byteLength":44,"uri":"data:application/octet-stream;base64,)" + base64_of(bytes) + "\"}");
        CHECK_FALSE(refusal_of_model(model_file(by_uri)));
        CHECK(refusal_of_model(model_file(triangle_json())) ==
              refusal_at(refusal_reason::buffer_without_data, buffers));

        const std::string outside =
            with(triangle_json(), R"({"byteLength":44})", R"({"byteLength":44,"uri":"mesh%201.bin"})");
        const auto file = model_file(outside);
        const std::array<std::span<const std::byte>, 1> given{bytes};
        CHECK_FALSE(refusal_of_model(file, file_access::files, given));
        work_count work;
        CHECK(open_document(file, file_access::files, work).requests[0].path == "mesh 1.bin");
        CHECK(refusal_of_model(file, file_access::none) == refusal_at(refusal_reason::external_without_files, buffers));
        CHECK(refusal_of_model(model_file(triangle_json(), bytes), file_access::none) ==
              refusal_at(refusal_reason::external_without_files, images));
        const std::string later = with(triangle_json(), R"({"uri":"../textures/wood%20a.png"},)",
                                       R"({"uri":"data:image/png;base64,iVBORw0="},{"uri":"wood.png"},)");
        CHECK(refusal_of_model(model_file(later, bytes), file_access::none) ==
              refusal_at(refusal_reason::external_without_files, images, 1));
    }

    TEST_CASE("AnImageIsHandedOutWhereItLiesAndNothingIsCopied") {
        const std::string viewed =
            with(triangle_json(), R"("byteLength":6}])", R"("byteLength":6},{"buffer":0,"byteLength":4}])");
        const std::string three = with(viewed, R"(iVBORw0="}])", R"(iVBORw0="},{"bufferView":2}])");
        const auto file = model_file(three, triangle_bytes());
        work_count work;
        opened_document opened = open_document(file, file_access::files, work);
        const std::array<std::byte, 3> given{std::byte{0xFF}, std::byte{0xD8}, std::byte{0xFF}};
        const std::array<std::span<const std::byte>, 1> files{given};
        const loaded_document loaded = load_document(std::move(opened), files, work);
        const auto image = [&](std::uint32_t index) {
            return image_of(loaded, image_index::check(index, loaded.images.size(), {}));
        };

        CHECK(image(0).origin == byte_origin::external);
        CHECK(image(0).uri == "../textures/wood%20a.png");
        CHECK(image(0).request == 0);
        CHECK(image(0).bytes.data() == given.data());
        CHECK(image(1).origin == byte_origin::data_uri);
        CHECK(image(1).uri.empty());
        CHECK(image(1).bytes.size() == 5);
        CHECK(image(2).origin == byte_origin::view);
        CHECK(image(2).bytes.size() == 4);
        CHECK(image(2).bytes.data() >= file.data());
        CHECK(image(2).bytes.data() + image(2).bytes.size() <= file.data() + file.size());
    }

    TEST_CASE("ExternalFilesAndAllBuffersTogetherStopAtTheirLimits") {
        // The reader refuses by the sizes alone, so no page of these is ever touched.
        const std::size_t largest = limits::file_bytes.most;
        const auto memory = std::make_unique_for_overwrite<std::byte[]>(largest + 1);
        const std::string three =
            with(triangle_json(), R"([{"byteLength":44}])",
                 R"([{"byteLength":4,"uri":"a.bin"},{"byteLength":4,"uri":"b.bin"},{"byteLength":4,"uri":"c.bin"}])");
        const auto file = model_file(with(three, "../textures/wood%20a.png", "data:image/png;base64,"));
        const std::span<const std::byte> whole{memory.get(), largest};
        const std::array<std::span<const std::byte>, 3> together{whole, whole, whole};
        CHECK(refusal_of_model(file, file_access::files, together) ==
              refusal_at(refusal_reason::external_files_too_large, buffers, 2, 768 * mebibyte, 512 * mebibyte));
        const std::array<std::span<const std::byte>, 3> too_long{std::span{memory.get(), largest + 1}, whole, whole};
        CHECK(refusal_of_model(file, file_access::files, too_long) ==
              refusal_at(refusal_reason::file_too_large, buffers, 0, largest + 1, largest));

        // Images count against the files too.
        const std::string pictures =
            with(triangle_json(), R"([{"uri":"../textures/wood%20a.png"},{"uri":"data:image/png;base64,iVBORw0="}])",
                 R"([{"uri":"a.png"},{"uri":"b.png"},{"uri":"c.png"}])");
        CHECK(refusal_of_model(model_file(pictures, triangle_bytes()), file_access::files, together) ==
              refusal_at(refusal_reason::external_files_too_large, images, 2, 768 * mebibyte, 512 * mebibyte));

        // Two files within their limit and the binary chunk are more than all buffers together may be.
        const std::string mixed =
            with(triangle_json(), R"([{"byteLength":44}])",
                 R"([{"byteLength":44},{"byteLength":4,"uri":"a.bin"},{"byteLength":4,"uri":"b.bin"}])");
        const std::array<std::span<const std::byte>, 2> two{whole, whole};
        const auto with_chunk =
            model_file(with(mixed, "../textures/wood%20a.png", "data:image/png;base64,"), triangle_bytes());
        CHECK(refusal_of_model(with_chunk, file_access::files, two) ==
              refusal_at(refusal_reason::buffers_too_large, buffers, 2, 512 * mebibyte + 44, 512 * mebibyte));
    }

    TEST_CASE("OneFileIsAskedForOnceHoweverManyEntriesNameIt") {
        const auto entries = [](const std::string& entry) { return "[" + entry + repeated("," + entry, 65535) + "]"; };
        const std::string text = R"({"asset":{"version":"2.0"},"buffers":)" +
                                 entries(R"({"byteLength":1,"uri":"../big.bin"})") + R"(,"images":)" +
                                 entries(R"({"uri":"x/../../big.bin"})") + "}";
        const auto file = model_file(text);
        work_count work;
        opened_document opened = open_document(file, file_access::files, work);
        REQUIRE(opened.requests.size() == 1);
        const std::array<std::byte, 4> content{};
        const std::array<std::span<const std::byte>, 1> given{content};
        CHECK_FALSE(refusal_of([&] { static_cast<void>(load_document(std::move(opened), given, work)); }));

        // Declared lengths past the limit together are refused before any file is asked for.
        const auto declared = model_file(R"({"asset":{"version":"2.0"},"buffers":[)"
                                         R"({"byteLength":209715200,"uri":"a.bin"},)"
                                         R"({"byteLength":209715200,"uri":"a.bin"},)"
                                         R"({"byteLength":209715200,"uri":"a.bin"}]})");
        CHECK(refusal_of([&] { static_cast<void>(open_document(declared, file_access::files, work)); }) ==
              refusal_at(refusal_reason::buffers_too_large, buffers, 2, 600 * mebibyte, 512 * mebibyte));
    }

    TEST_CASE("PathsAreDecodedOnceNormalisedAndCountedAboveTheFolder") {
        struct path_case {
            std::string_view uri;
            std::string_view path;
            std::uint32_t levels;
        };
        constexpr std::array<path_case, 11> paths{{
            {"a%20b.png", "a b.png", 0},
            {"textures//x.png", "textures/x.png", 0},
            {"a/./b/../c.png", "a/c.png", 0},
            {"x/../../y.png", "../y.png", 1},
            {"../../z.png", "../../z.png", 2},
            {"%2E%2E/q.png", "../q.png", 1},
            {"100%.png", "100%.png", 0},
            {"%2520.png", "%20.png", 0},
            {"console.png", "console.png", 0},
            {"com10.png", "com10.png", 0},
            {"nullable/aux1.bin", "nullable/aux1.bin", 0},
        }};
        for (const path_case& each : paths) {
            INFO(each.uri);
            work_count work;
            const auto file = model_file(with(triangle_json(), "../textures/wood%20a.png", each.uri), triangle_bytes());
            const opened_document opened = open_document(file, file_access::files, work);
            REQUIRE(opened.requests.size() == 1);
            CHECK(opened.requests[0].path == each.path);
            CHECK(opened.requests[0].levels_up == each.levels);
        }
        const auto refused = [](std::string_view uri) {
            return refusal_of_text(with(triangle_json(), "../textures/wood%20a.png", uri));
        };
        const refusal rooted = refusal_at(refusal_reason::external_path_rooted, images);
        const refusal character = refusal_at(refusal_reason::external_path_character, images);
        const refusal no_file = refusal_at(refusal_reason::external_path_names_no_file, images);
        CHECK(refused("/x.png") == rooted);
        CHECK(refused("file:x.png") == character);
        CHECK(refused(R"(\\\\host\\x.png)") == character);
        CHECK(refused("%7F.png") == character);
        CHECK(refused("%C2%85.png") == character);
        CHECK(refused("%FF.png") == character);
        CHECK(refused("") == no_file);
        CHECK(refused(".") == no_file);
        CHECK(refused("a/b/..") == no_file);
        CHECK(refused("a/") == no_file);
        CHECK(refused(std::string(4097, 'a')) == refusal_at(refusal_reason::string_too_long, images, 0, 4097, 4096));

        // Names Windows opens as a device, and parts whose last dot or space it drops, on every platform alike.
        for (const std::string_view name :
             {"CON", "nul.txt", "Aux%20.png", "textures/PRN", "con/x.png", "COM0", "lpt9.bin", "com%C2%B9",
              "LPT%C2%B2.png", "COM%C2%B3", "conin$", "CONOUT$.txt"}) {
            INFO(name);
            CHECK(refused(name) == refusal_at(refusal_reason::external_path_device_name, images));
        }
        for (const std::string_view name : {"x.png.", "x.png%20", "a./x.png", "a%20/x.png", "..."}) {
            INFO(name);
            CHECK(refused(name) == refusal_at(refusal_reason::external_path_part_ending, images));
        }
    }
}
