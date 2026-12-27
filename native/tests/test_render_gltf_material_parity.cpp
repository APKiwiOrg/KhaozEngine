#include "doctest_skip.hpp"
#include "gltf_test_fixture_io.hpp"
#include "gltf_test_support.hpp"
#include "render/gltf/document.hpp"
#include "render/gltf/geometry.hpp"
#include "render/gltf/materials.hpp"
#include "render/gltf/refusal.hpp"
#include "render/gltf/skinned_geometry.hpp"
#include "render/gltf/uri.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <optional>
#include <set>
#include <span>
#include <string>
#include <string_view>
#include <vector>

// The material record of every part and of the single form against what GltfLoader picks. fixtures/gltf/README.md
// says how the committed list was made.
namespace {

using namespace khaoz::test::gltf;

constexpr char material_fixtures[] = "fixtures/gltf";
constexpr khaoz::fp::runtime_math math{true, true};

// below is the folder of the model under the root of the list, where an external file is named from.
std::string image_row(const loaded_document& document, std::optional<image_index> image,
                      const std::filesystem::path& below) {
    if (!image)
        return "-";
    const auto handout = image_of(document, *image);
    std::string out;
    if (handout.origin == byte_origin::external)
        out = (below / path_of_uri(handout.uri, {}).path).lexically_normal().generic_string() + ':';
    return out + std::to_string(handout.bytes.size()) + ':' + hexadecimal<16>(hash_bytes(handout.bytes));
}

std::string record_row(const loaded_document& document, std::optional<material_index> material,
                       const std::filesystem::path& below) {
    const auto record = material_record_of(document, material);
    const auto bits = [](float value) { return hexadecimal<8>(std::bit_cast<std::uint32_t>(value)); };
    std::string row = material ? std::to_string(material->get()) : "-";
    row += " base=" + image_row(document, record.base_color, below);
    row += " normal=" + image_row(document, record.normal, below);
    row += " mr=" + image_row(document, record.metallic_roughness, below);
    row += " emissive=" + image_row(document, record.emissive, below);
    row += " cutoff=" + bits(record.alpha_cutoff) + " factor=" + bits(record.emissive_factor[0]) + ' ' +
           bits(record.emissive_factor[1]) + ' ' + bits(record.emissive_factor[2]);
    return row + '\n';
}

std::string material_rows(const loaded_document& document, work_count baseline, const std::filesystem::path& below) {
    std::string out;
    try {
        auto work = baseline;
        const auto parts = load_material_parts(document, math, work);
        out += "parts " + std::to_string(parts.size()) + '\n';
        for (const auto& part : parts)
            out += record_row(document, part.material, below);
    } catch (const refused& error) {
        REQUIRE(error.record().reason == refusal_reason::no_triangles);
        out += "parts NoTriangles\n";
    }
    try {
        auto work = baseline;
        const auto mesh = load_skinned_part_geometry(document, math, work);
        out += "skinned " + std::to_string(mesh.parts.size()) + '\n';
        for (const auto& part : mesh.parts)
            out += record_row(document, part.material, below);
    } catch (const refused& error) {
        const bool none = error.record().reason == refusal_reason::no_skinned_mesh;
        REQUIRE((none || error.record().reason == refusal_reason::skin_joint_limit));
        out += none ? "skinned NoSkinnedMesh\n" : "skinned SkinJointLimitExceeded\n";
    }
    auto work = baseline;
    return out + "single " + record_row(document, single_material(document, work), below);
}

// Lines that start with # say what the managed tool saw beside the rows.
std::vector<std::string> material_list() {
    auto lines = lines_of(read_text(std::filesystem::path{material_fixtures} / "materials.txt"));
    std::erase_if(lines, [](const auto& line) { return line.starts_with('#'); });
    return lines;
}

void compare_materials(const std::filesystem::path& root, std::string_view prefix, std::set<std::string> remaining) {
    const auto expected = material_list();
    REQUIRE_FALSE(expected.empty());
    REQUIRE(expected.front() == "materials");
    const auto is_header = [](const auto& row) { return row.starts_with("built ") || row.starts_with("repo "); };
    for (auto line = expected.begin() + 1; line != expected.end();) {
        const auto& header = *line++;
        REQUIRE(is_header(header));
        const auto end = std::find_if(line, expected.end(), is_header);
        if (header.starts_with(prefix)) {
            INFO(header);
            const auto path = header.substr(prefix.size());
            REQUIRE(remaining.erase(path) == 1);
            const auto actual = read_model(root, path, [&](const auto& document, const auto& work) {
                return material_rows(document, work, std::filesystem::path{path}.parent_path());
            });
            const auto rows = lines_of(actual);
            const auto [left, right] = std::mismatch(line, end, rows.begin(), rows.end());
            INFO("managed: " << (left == end ? "" : *left));
            INFO("native:  " << (right == rows.end() ? "" : *right));
            CHECK((left == end && right == rows.end()));
        }
        line = end;
    }
    CHECK(remaining.empty());
}

} // namespace

TEST_SUITE("RenderGltfMaterialParity") {
    TEST_CASE("BuiltModelsMatchTheManagedMaterialChoices") {
        std::set<std::string> models;
        for (const std::string_view folder : {"models", "skin-models", "material-models"}) {
            for (const auto& entry :
                 std::filesystem::directory_iterator(std::filesystem::path{material_fixtures} / folder))
                if (entry.is_regular_file() && entry.path().extension() == ".glb")
                    models.insert(std::string{folder} + '/' + entry.path().filename().generic_string());
        }
        REQUIRE(models.size() == 36);
        compare_materials(material_fixtures, "built ", models);
    }
}

TEST_SUITE("RenderGltfMaterialRepositoryModels") {
    TEST_CASE("RepositoryModelsMatchTheManagedMaterialChoices") {
        const auto root = repository_root();
        const auto models = repository_models();
        if (!has_repository_models(root, models)) {
            khaoz::test::skip_case("no model of the repository stands under the root");
            return;
        }
        compare_materials(root, "repo ", models);
    }
}
