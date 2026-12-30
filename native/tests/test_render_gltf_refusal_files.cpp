#include "gltf_test_fixture_io.hpp"
#include "gltf_test_json.hpp"
#include "render/gltf/animations.hpp"
#include "render/gltf/geometry.hpp"
#include "render/gltf/glb.hpp"
#include "render/gltf/refusal.hpp"
#include "render/gltf/skinned_geometry.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <charconv>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <filesystem>
#include <map>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

// refused.txt holds damaged copies of the fixtures, each made of one model and a few edits. This side checks the
// reason of the reader, and GltfLoaderRefusalTests checks what the loader of today throws for the same file.
namespace {

using namespace khaoz::test::gltf;

constexpr char refused_list[] = "fixtures/gltf/refused.txt";

// In the order of refusal_reason.
constexpr std::array reason_names{
    "file_too_large",
    "json_too_large",
    "buffers_too_large",
    "json_too_deep",
    "table_too_long",
    "too_many_primitives",
    "too_many_attributes",
    "node_too_deep",
    "accessor_too_long",
    "decoded_bytes_over_budget",
    "visits_over_budget",
    "sparse_over_accessor",
    "string_too_long",
    "arithmetic_overflow",
    "number_over_32_bits",
    "range_outside_bytes",
    "glb_header_truncated",
    "glb_bad_magic",
    "glb_bad_version",
    "glb_length_past_file",
    "glb_bytes_after_length",
    "glb_chunk_head_truncated",
    "glb_chunk_empty",
    "glb_chunk_unpadded",
    "glb_chunk_past_length",
    "glb_json_not_first",
    "glb_chunk_repeated",
    "glb_binary_not_second",
    "index_out_of_range",
    "view_empty",
    "view_past_buffer",
    "view_stride_invalid",
    "view_stride_over_length",
    "accessor_empty",
    "accessor_normalized_type",
    "accessor_offset_without_view",
    "accessor_bounds_size",
    "accessor_stride_below_element",
    "index_view_format",
    "vertex_element_unaligned",
    "accessor_unaligned",
    "accessor_past_view",
    "accessor_value_outside_bounds",
    "sparse_empty",
    "sparse_index_type",
    "sparse_view_strided",
    "sparse_index_out_of_range",
    "primitive_mode_unknown",
    "attribute_count_mismatch",
    "attribute_format",
    "attribute_overlap",
    "position_not_finite",
    "normal_not_unit",
    "tangent_sign",
    "tangent_not_unit",
    "joint_invalid",
    "joint_out_of_range",
    "weight_set_missing",
    "weight_sets_differ",
    "weight_sum",
    "index_format",
    "index_sparse",
    "index_view_target",
    "index_view_strided",
    "index_count_for_mode",
    "index_past_vertices",
    "index_past_vertices_undrawn",
    "index_restart_value",
    "node_two_parents",
    "node_cycle",
    "scene_root_has_parent",
    "node_matrix_with_parts",
    "node_matrix_not_affine",
    "node_matrix_not_invertible",
    "node_matrix_not_decomposable",
    "node_translation_not_finite",
    "node_rotation_not_unit",
    "node_scale_not_finite",
    "morph_weights_without_mesh",
    "skin_without_mesh",
    "skinned_mesh_without_joints",
    "skin_without_joints",
    "skin_joints_in_two_trees",
    "inverse_binds_count",
    "inverse_binds_format",
    "inverse_binds_view_target",
    "inverse_bind_matrix",
    "animation_input_format",
    "animation_output_format",
    "animation_output_count",
    "animation_view",
    "json_invalid",
    "json_invalid_text",
    "json_duplicate_member",
    "json_wrong_type",
    "json_not_an_integer",
    "json_number_not_finite",
    "json_array_length",
    "json_unknown_value",
    "asset_version_unsupported",
    "required_extension_unknown",
    "extension_not_listed",
    "mesh_morph_targets_differ",
    "mesh_morph_weights_count",
    "buffer_without_data",
    "buffer_empty",
    "buffer_too_short",
    "data_uri_unsupported",
    "data_uri_invalid_base64",
    "external_without_files",
    "external_path_rooted",
    "external_path_character",
    "external_path_names_no_file",
    "external_files_too_large",
    "external_path_device_name",
    "external_path_part_ending",
    "material_value_out_of_range",
    "image_view_target",
    "primitive_attributes_empty",
    "morph_target_empty",
    "corners_over_budget",
    "invalid_world_transform",
    "no_triangles",
    "weld_probes_over_budget",
    "vertices_over_budget",
    "keys_over_budget",
    "no_skinned_mesh",
    "skin_joint_limit",
    "skin_joint_index",
    "animation_sparse_rotation",
    "incompatible_skin",
    "accessor_value_not_finite",
};
static_assert(reason_names.size() == static_cast<std::size_t>(refusal_reason::accessor_value_not_finite) + 1);

std::vector<std::string> fields_of(const std::string& line) {
    std::vector<std::string> fields;
    std::size_t begin = 0;
    for (std::size_t tab = line.find('\t'); tab != std::string::npos; tab = line.find('\t', begin)) {
        fields.push_back(line.substr(begin, tab - begin));
        begin = tab + 1;
    }
    fields.push_back(line.substr(begin));
    return fields;
}

bool exact_outcome(std::string_view outcome) {
    if (outcome.find('|') != std::string_view::npos)
        return false;
    if (const std::size_t details = outcome.find(' '); details != std::string_view::npos) {
        constexpr std::array<std::string_view, 8> structured{
            "GltfImportDataException:MalformedModel",
            "GltfImportStateException:LimitExceeded",
            "GltfImportStateException:NoSkinnedMesh",
            "GltfImportStateException:NoTriangles",
            "GltfImportStateException:SkinJointIndexOutsideRange",
            "GltfImportStateException:SkinJointLimitExceeded",
            "GltfImportStateException:ValidationFailed",
            "MeshIndexStateException:SourceIndexOutsideVertexCount",
        };
        return std::ranges::find(structured, outcome.substr(0, details)) != structured.end();
    }
    constexpr std::array<std::string_view, 11> exact{
        "loads",
        "ArgumentException",
        "DirectoryNotFoundException",
        "FileNotFoundException",
        "InvalidOperationException",
        "LinkException",
        "ModelException",
        "NotImplementedException",
        "NotSupportedException",
        "SchemaException",
        "UnauthorizedAccessException",
    };
    return std::ranges::find(exact, outcome) != exact.end();
}

bool valid_outcomes(std::string_view column, bool path) {
    const std::size_t arrow = column.find("=>");
    if (arrow != std::string_view::npos) {
        const auto future = column.substr(arrow + 2);
        if (future.find("=>") != std::string_view::npos || !exact_outcome(future))
            return false;
    }
    const auto today = column.substr(0, arrow);
    if (const auto pipe = today.find('|'); pipe != std::string_view::npos)
        return exact_outcome(today.substr(0, pipe)) && exact_outcome(today.substr(pipe + 1));
    return exact_outcome(today) || (path && arrow != std::string_view::npos && today == "HostPathIoFailure");
}

std::size_t number_of(std::string_view text) {
    std::size_t value = 0;
    const auto end = std::from_chars(text.data(), text.data() + text.size(), value).ptr;
    REQUIRE(end == text.data() + text.size());
    return value;
}

// ~N..M*text~ stands for the text once for each i from N up to but excluding M, with ^ as i and & as i + 1.
std::string expanded(std::string text) {
    for (std::size_t open = text.find('~'); open != std::string::npos; open = text.find('~', open)) {
        const std::size_t dots = text.find("..", open);
        const std::size_t star = text.find('*', dots);
        const std::size_t close = text.find('~', star);
        REQUIRE(close != std::string::npos);
        const std::size_t first = number_of(std::string_view{text}.substr(open + 1, dots - open - 1));
        const std::size_t past = number_of(std::string_view{text}.substr(dots + 2, star - dots - 2));
        const std::string part = text.substr(star + 1, close - star - 1);
        std::string run;
        for (std::size_t i = first; i < past; ++i) {
            for (const char character : part) {
                if (character == '^' || character == '&')
                    run += std::to_string(i + (character == '&' ? 1 : 0));
                else
                    run += character;
            }
        }
        text.replace(open, close + 1 - open, run);
        open += run.size();
    }
    return text;
}

std::vector<std::byte> bytes_of(std::string_view hex) {
    std::vector<std::byte> bytes;
    REQUIRE(hex.size() % 2 == 0);
    for (std::size_t at = 0; at < hex.size(); at += 2) {
        unsigned value = 0;
        REQUIRE(std::from_chars(hex.data() + at, hex.data() + at + 2, value, 16).ptr == hex.data() + at + 2);
        bytes.push_back(static_cast<std::byte>(value));
    }
    return bytes;
}

void overwrite(std::span<std::byte> target, std::size_t at, std::span<const std::byte> with_bytes) {
    REQUIRE(at + with_bytes.size() <= target.size());
    std::ranges::copy(with_bytes, target.begin() + static_cast<std::ptrdiff_t>(at));
}

// The fixture with the edits of one row, made in their order for the chunks and then for the whole file.
std::vector<std::byte> damaged(const std::vector<std::byte>& file, std::span<const std::string> edits) {
    std::uint32_t json_length = 0;
    std::memcpy(&json_length, file.data() + 12, sizeof(json_length));
    std::string json(json_length, '\0');
    std::memcpy(json.data(), file.data() + 20, json_length);
    std::vector<std::byte> binary;
    if (file.size() > 28 + std::size_t{json_length})
        binary.assign(file.begin() + 28 + static_cast<std::ptrdiff_t>(json_length), file.end());
    std::size_t edit = 0;
    for (; edit < edits.size() && (edits[edit] == "json" || edits[edit] == "bin"); edit += 3) {
        if (edits[edit] == "json")
            json = with(std::move(json), edits[edit + 1], expanded(edits[edit + 2]));
        else
            overwrite(binary, number_of(edits[edit + 1]), bytes_of(edits[edit + 2]));
    }
    json.erase(json.find_last_not_of(' ') + 1);
    std::vector<std::byte> result = model_file(json, binary);
    while (edit < edits.size()) {
        if (edits[edit] == "file") {
            overwrite(result, number_of(edits[edit + 1]), bytes_of(edits[edit + 2]));
            edit += 3;
        } else if (edits[edit] == "cut") {
            result.resize(number_of(edits[edit + 1]));
            edit += 2;
        } else {
            REQUIRE(edits[edit] == "grow");
            const std::vector<std::byte> more = bytes_of(edits[edit + 1]);
            result.insert(result.end(), more.begin(), more.end());
            edit += 2;
        }
    }
    return result;
}

void build(const loaded_document& document, std::string_view entry, work_count& work) {
    constexpr khaoz::fp::runtime_math math{true, true};
    if (entry == "parts") {
        static_cast<void>(load_material_parts(document, math, work));
    } else if (entry == "skinned") {
        static_cast<void>(load_skinned(document, math, work));
    } else {
        REQUIRE(entry == "clips");
        static_cast<void>(read_animations(document, work));
    }
}

std::optional<refusal> answer(std::span<const std::byte> file, const std::filesystem::path& folder,
                              std::string_view entry) {
    return refusal_of([&] {
        work_count work;
        opened_document opened = open_document(file, file_access::files, work);
        std::vector<std::vector<std::byte>> held;
        held.reserve(opened.requests.size());
        for (const external_request& request : opened.requests)
            held.push_back(read_file(folder / request.path, limits::file_bytes.most));
        const std::vector<std::span<const std::byte>> files(held.begin(), held.end());
        build(load_document(std::move(opened), files, work), entry, work);
    });
}

} // namespace

TEST_SUITE("RenderGltfRefusalFiles") {
    TEST_CASE("EveryDamagedFixtureIsRefusedWithItsReason") {
        const std::vector<std::string> lines = lines_of(read_text(refused_list));
        REQUIRE(lines.size() == 117);
        REQUIRE(lines.front() == "refused");
        std::map<std::string, std::vector<std::byte>> models;
        for (std::size_t line = 1; line < lines.size(); ++line) {
            // reason, label, entry, model, bytes outcome, path outcome, edits
            const std::vector<std::string> fields = fields_of(lines[line]);
            REQUIRE(fields.size() >= 6);
            INFO(fields[0] << ' ' << fields[1]);
            REQUIRE(valid_outcomes(fields[4], false));
            REQUIRE(valid_outcomes(fields[5], true));
            const std::filesystem::path model = std::filesystem::path{"fixtures/gltf"} / fields[3];
            std::vector<std::byte>& file = models[fields[3]];
            if (file.empty())
                file = read_file(model, limits::file_bytes.most);
            const auto edits = std::span{fields}.subspan(6);
            const auto damaged_file = damaged(file, edits);
            const std::optional<refusal> refused = answer(damaged_file, model.parent_path(), fields[2]);
            if (!refused) {
                FAIL_CHECK("accepted");
                continue;
            }
            CHECK(std::string_view{reason_names[static_cast<std::size_t>(refused->reason)]} == fields[0]);
            if (fields[0] == "json_too_deep" || fields[0] == "json_invalid_text" ||
                fields[0] == "json_duplicate_member") {
                const auto text = read_glb(damaged_file).json.bytes();
                const auto text_refusal = answer(text, model.parent_path(), fields[2]);
                CHECK(text_refusal == refused);
            }
        }
    }
}
