#include "doctest_skip.hpp"
#include "environment.hpp"
#include "gltf_test_support.hpp"
#include "render/gltf/document.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <bit>
#include <charconv>
#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <iterator>
#include <span>
#include <sstream>
#include <string>
#include <string_view>
#include <system_error>
#include <utility>
#include <vector>

// What the reader reads from a model against what SharpGLTF reads from it. fixtures/gltf/README.md says how the
// committed lists were made.
namespace {

using namespace khaoz::render::gltf;

template <std::size_t Digits> std::string hexadecimal(std::uint64_t value) {
    char text[16];
    const auto end = std::to_chars(std::begin(text), std::end(text), value, 16).ptr;
    const std::string result(std::begin(text), end);
    return std::string(Digits - result.size(), '0') + result;
}

void add_bits(std::string& line, std::span<const float> values) {
    for (const float value : values)
        line += ' ' + hexadecimal<8>(std::bit_cast<std::uint32_t>(value));
}

void add_bits(std::string& line, float value) { add_bits(line, std::span<const float>{&value, 1}); }

// FNV-1a over the elements packed without gaps, sparse entries applied and zeros where there is no view.
std::uint64_t hash_of(const checked_accessor& accessor) {
    const std::size_t size = accessor.element_bytes;
    std::vector<std::byte> packed(std::size_t{accessor.count} * size);
    for (std::size_t element = 0; accessor.base.size() != 0 && element < accessor.count; ++element) {
        const auto from = accessor.base.bytes().subspan(element * accessor.stride, size);
        std::copy(from.begin(), from.end(), packed.begin() + static_cast<std::ptrdiff_t>(element * size));
    }
    if (accessor.sparse) {
        const checked_sparse& sparse = *accessor.sparse;
        for (std::uint32_t entry = 0; entry < sparse.count; ++entry) {
            const std::uint32_t key = sparse.key_type == component_type::u8 ? sparse.keys.u8(entry)
                                      : sparse.key_type == component_type::u16
                                          ? sparse.keys.u16(std::uint64_t{entry} * 2)
                                          : sparse.keys.u32(std::uint64_t{entry} * 4);
            const auto from = sparse.values.bytes().subspan(entry * size, size);
            std::copy(from.begin(), from.end(), packed.begin() + static_cast<std::ptrdiff_t>(key * size));
        }
    }
    std::uint64_t hash = 14695981039346656037ULL;
    for (const std::byte value : packed)
        hash = (hash ^ std::to_integer<std::uint64_t>(value)) * 1099511628211ULL;
    return hash;
}

void add_tables(std::string& text, const document_tables& tables) {
    std::size_t primitives = 0;
    for (const mesh_row& mesh : tables.meshes)
        primitives += mesh.primitives.size();
    const std::pair<std::string_view, std::size_t> sizes[] = {{"buffers", tables.buffers.size()},
                                                              {"views", tables.views.size()},
                                                              {"accessors", tables.accessors.size()},
                                                              {"meshes", tables.meshes.size()},
                                                              {"primitives", primitives},
                                                              {"nodes", tables.nodes.size()},
                                                              {"skins", tables.skins.size()},
                                                              {"animations", tables.animations.size()},
                                                              {"images", tables.images.size()},
                                                              {"textures", tables.textures.size()},
                                                              {"samplers", tables.samplers.size()},
                                                              {"materials", tables.materials.size()},
                                                              {"scenes", tables.scenes.size()}};
    text += "tables";
    for (const auto& [name, size] : sizes)
        text += ' ' + std::string{name} + '=' + std::to_string(size);
    text += '\n';
}

void add_accessors(std::string& text, std::span<const checked_accessor> accessors) {
    constexpr std::string_view elements[] = {"SCALAR", "VEC2", "VEC3", "VEC4", "MAT2", "MAT3", "MAT4"};
    for (std::size_t index = 0; index < accessors.size(); ++index) {
        const checked_accessor& accessor = accessors[index];
        text += "accessor " + std::to_string(index) + ' ' + std::to_string(static_cast<unsigned>(accessor.component)) +
                ' ' + std::string{elements[static_cast<std::size_t>(accessor.element)]} + ' ' +
                (accessor.normalized ? '1' : '0') + ' ' + std::to_string(accessor.count) + ' ' +
                hexadecimal<16>(hash_of(accessor)) + '\n';
    }
}

void add_numbers(std::string& text, const document_tables& tables) {
    const auto line = [&](std::string_view kind, std::size_t index, std::string_view name,
                          std::span<const float> values) {
        text += std::string{kind} + ' ' + std::to_string(index) + ' ' + std::string{name};
        add_bits(text, values);
        text += '\n';
    };
    for (std::size_t index = 0; index < tables.nodes.size(); ++index) {
        const node_row& node = tables.nodes[index];
        if (node.matrix)
            line("node", index, "matrix", *node.matrix);
        if (node.translation)
            line("node", index, "translation", *node.translation);
        if (node.rotation)
            line("node", index, "rotation", *node.rotation);
        if (node.scale)
            line("node", index, "scale", *node.scale);
        if (!node.weights.empty())
            line("node", index, "weights", node.weights);
    }
    for (std::size_t index = 0; index < tables.meshes.size(); ++index)
        if (!tables.meshes[index].weights.empty())
            line("mesh", index, "weights", tables.meshes[index].weights);
    for (std::size_t index = 0; index < tables.materials.size(); ++index) {
        const material_row& material = tables.materials[index];
        text += "material " + std::to_string(index) + " base";
        add_bits(text, material.base_color_factor);
        text += " metallic";
        add_bits(text, material.metallic_factor);
        text += " roughness";
        add_bits(text, material.roughness_factor);
        text += " normal";
        add_bits(text, material.normal_scale);
        text += " occlusion";
        add_bits(text, material.occlusion_strength);
        text += " emissive";
        add_bits(text, material.emissive_factor);
        text += " strength";
        if (material.emissive_strength)
            add_bits(text, *material.emissive_strength);
        else
            text += " -";
        text += " cutoff";
        add_bits(text, material.alpha_cutoff);
        text += '\n';
    }
}

std::string read_text(const std::filesystem::path& path) {
    std::ifstream stream(path, std::ios::binary);
    INFO(path.string());
    REQUIRE(stream.good());
    return {std::istreambuf_iterator<char>(stream), std::istreambuf_iterator<char>()};
}

// Reads nothing of a file that is longer than the reader allows.
std::vector<std::byte> read_file(const std::filesystem::path& path, std::uint64_t most) {
    INFO(path.string());
    std::error_code error;
    const std::uint64_t size = std::filesystem::file_size(path, error);
    REQUIRE_FALSE(error);
    REQUIRE(size <= most);
    std::string content(static_cast<std::size_t>(size), '\0');
    std::ifstream stream(path, std::ios::binary);
    stream.read(content.data(), static_cast<std::streamsize>(size));
    REQUIRE(static_cast<std::uint64_t>(stream.gcount()) == size);
    const auto bytes = std::as_bytes(std::span{content});
    return {bytes.begin(), bytes.end()};
}

std::string facts_of(const std::filesystem::path& folder, const std::string& name) {
    const std::filesystem::path model = folder / name;
    const std::vector<std::byte> file = read_file(model, limits::file_bytes.most);
    const std::filesystem::path below = std::filesystem::path{name}.parent_path();
    const auto levels = std::distance(below.begin(), below.end());
    work_count work;
    opened_document opened = open_document(file, file_access::files, work);
    std::vector<std::vector<std::byte>> held;
    held.reserve(opened.requests.size());
    std::uint64_t left = limits::external_bytes.most;
    for (const external_request& request : opened.requests) {
        INFO(request.path);
        REQUIRE(std::cmp_less_equal(request.levels_up, levels)); // stays inside the folder
        held.push_back(read_file(model.parent_path() / request.path, std::min(limits::file_bytes.most, left)));
        left -= held.back().size();
    }
    const std::vector<std::span<const std::byte>> files(held.begin(), held.end());
    const loaded_document loaded = load_document(std::move(opened), files, work);

    std::string text = "model " + name + '\n';
    add_tables(text, loaded.tables);
    add_accessors(text, loaded.content.accessors);
    add_numbers(text, loaded.tables);
    return text;
}

std::vector<std::string> lines_of(const std::string& text) {
    std::vector<std::string> lines;
    std::istringstream stream(text);
    for (std::string line; std::getline(stream, line);) {
        if (line.ends_with('\r'))
            line.pop_back();
        lines.push_back(line);
    }
    return lines;
}

struct comparison {
    std::filesystem::path list;
    std::filesystem::path folder;
    std::size_t models;
};

// Every model the list names, read from the folder, gives the lines of the list.
void compare(const comparison& of) {
    const std::vector<std::string> expected = lines_of(read_text(of.list));
    std::vector<std::string> actual;
    std::size_t read = 0;
    for (const std::string& line : expected) {
        if (!line.starts_with("model "))
            continue;
        ++read;
        INFO(line);
        std::string facts;
        CHECK_NOTHROW(facts = facts_of(of.folder, line.substr(6)));
        const std::vector<std::string> added = lines_of(facts);
        actual.insert(actual.end(), added.begin(), added.end());
    }
    CHECK(read == of.models);
    const auto [left, right] = std::mismatch(expected.begin(), expected.end(), actual.begin(), actual.end());
    INFO("first difference at line " << (left - expected.begin() + 1));
    INFO("SharpGLTF: " << (left == expected.end() ? std::string{} : *left));
    INFO("reader:    " << (right == actual.end() ? std::string{} : *right));
    CHECK((left == expected.end() && right == actual.end()));
}

} // namespace

TEST_SUITE("RenderGltfParity") {
    TEST_CASE("TheBuiltModelsReadAsSharpGltfReadsThem") {
        const std::filesystem::path fixtures = "fixtures/gltf";
        compare({fixtures / "built.txt", fixtures, 6});
    }
}

// The models stand outside native/. A job that builds the exported tree names the checkout in the environment.
TEST_SUITE("RenderGltfRepositoryModels") {
    TEST_CASE("EveryModelOfTheRepositoryReadsAsSharpGltfReadsIt") {
        const std::string given = khaoz::test::env_value("KHAOZ_REPOSITORY_ROOT");
        const std::filesystem::path root =
            given.empty() ? std::filesystem::path{KHAOZ_REPOSITORY_ROOT} : std::filesystem::path{given};
        const std::filesystem::path list = "fixtures/gltf/repository-models.txt";
        const std::vector<std::string> lines = lines_of(read_text(list));
        const bool any = std::any_of(lines.begin(), lines.end(), [&](const std::string& line) {
            return line.starts_with("model ") && std::filesystem::exists(root / line.substr(6));
        });
        if (!any) {
            khaoz::test::skip_case("no model of the repository stands under the root");
            return;
        }
        compare({list, root, 24});
    }
}
