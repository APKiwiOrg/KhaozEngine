#include "doctest_skip.hpp"
#include "environment.hpp"
#include "gltf_test_support.hpp"
#include "render/gltf/document.hpp"
#include "render/gltf/geometry.hpp"
#include "render/gltf/world_matrices.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bit>
#include <charconv>
#include <chrono>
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

template <class Read> auto read_model(const std::filesystem::path& folder, const std::string& name, const Read& read) {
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
    return read(loaded, work);
}

std::string facts_of(const std::filesystem::path& folder, const std::string& name) {
    return read_model(folder, name, [&](const loaded_document& loaded, const work_count&) {
        std::string text = "model " + name + '\n';
        add_tables(text, loaded.tables);
        add_accessors(text, loaded.content.accessors);
        add_numbers(text, loaded.tables);
        return text;
    });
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

constexpr std::uint64_t fnv_start = 14695981039346656037ULL;

std::uint64_t hash_bytes(std::span<const std::byte> bytes, std::uint64_t hash = fnv_start) {
    for (const std::byte value : bytes)
        hash = (hash ^ std::to_integer<std::uint64_t>(value)) * 1099511628211ULL;
    return hash;
}

std::string mesh_summary(const rigid_mesh& mesh) {
    const auto vertices = hash_bytes(std::as_bytes(std::span{mesh.vertices}));
    const auto indices = hash_bytes(std::as_bytes(std::span{mesh.indices}));
    return std::to_string(mesh.vertices.size()) + ' ' + std::to_string(mesh.indices.size()) + ' ' +
           hexadecimal<16>(vertices) + ' ' + hexadecimal<16>(indices) + '\n';
}

template <class Write> void add_geometry(std::string& text, std::string_view kind, const Write& write) {
    std::string row;
    try {
        row = write();
    } catch (const refused& error) {
        REQUIRE(error.record().reason == refusal_reason::no_triangles);
        row = "none\n";
    }
    text += std::string{kind} + ' ' + row;
}

std::string geometry_facts(const loaded_document& document, work_count baseline, khaoz::fp::runtime_math math) {
    std::string text;
    add_geometry(text, "scene", [&] {
        auto work = baseline;
        return "1\n" + mesh_summary(load_geometry(document, math, work));
    });
    add_geometry(text, "groups", [&] {
        auto work = baseline;
        const auto groups = load_groups(document, math, work);
        std::string out = std::to_string(groups.size()) + '\n';
        for (const auto& mesh : groups)
            out += mesh_summary(mesh);
        return out;
    });
    add_geometry(text, "parts", [&] {
        auto work = baseline;
        const auto parts = load_material_parts(document, math, work);
        std::string out = std::to_string(parts.size()) + '\n';
        for (const auto& part : parts) {
            out += (part.material ? std::to_string(part.material->get()) : "-") + ' ';
            out += mesh_summary(part.mesh);
        }
        return out;
    });
    const auto names = load_named_nodes(document, math);
    auto hash = fnv_start;
    for (const auto& node : names) {
        const auto length = static_cast<std::uint32_t>(node.name.size());
        hash = hash_bytes(std::as_bytes(std::span{&length, 1}), hash);
        hash = hash_bytes(std::as_bytes(std::span{node.name.data(), node.name.size()}), hash);
        hash = hash_bytes(std::as_bytes(std::span{node.world}), hash);
    }
    return text + "nodes " + std::to_string(names.size()) + ' ' + hexadecimal<16>(hash) + '\n';
}

struct arithmetic_case {
    std::string_view tag;
    khaoz::fp::runtime_math math;
};

void compare_geometry(const arithmetic_case& arithmetic, const std::filesystem::path& root) {
    const auto given = khaoz::test::env_value("KHAOZ_GLTF_GEOMETRY_FACTS");
    const std::filesystem::path fixtures = "fixtures/gltf";
    const std::filesystem::path lists = given.empty() ? fixtures : std::filesystem::path{given};
    const auto expected = lines_of(read_text(lists / (std::string{arithmetic.tag} + ".txt")));
    REQUIRE_FALSE(expected.empty());
    REQUIRE(expected.front() == arithmetic.tag);
    const bool repo_available = std::filesystem::is_regular_file(root / "KhaozEngine.slnx");
    std::size_t built_count = 0, repo_count = 0;
    for (auto line = expected.begin() + 1; line != expected.end();) {
        const std::string& header = *line++;
        const bool is_built = header.starts_with("built ");
        REQUIRE((is_built || header.starts_with("repo ")));
        const auto end = std::find_if(line, expected.end(), [](const auto& row) {
            return row.starts_with("built ") || row.starts_with("repo ");
        });
        if (is_built)
            ++built_count;
        else
            ++repo_count;
        if (is_built || repo_available) {
            INFO(arithmetic.tag);
            INFO(header);
            const std::string actual = read_model(
                is_built ? fixtures : root, header.substr(is_built ? 6 : 5),
                [&](const auto& model, const auto& work) { return geometry_facts(model, work, arithmetic.math); });
            const auto rows = lines_of(actual);
            const auto [left, right] = std::mismatch(line, end, rows.begin(), rows.end());
            INFO("managed: " << (left == end ? "" : *left));
            INFO("native:  " << (right == rows.end() ? "" : *right));
            CHECK((left == end && right == rows.end()));
        }
        line = end;
    }
    CHECK(built_count == 10);
    CHECK(repo_count == 24);
}

void measure_geometry(const std::filesystem::path& root, const std::string& model) {
    const auto load = [&] {
        return read_model(root, model, [](const loaded_document& document, work_count work) {
            return load_geometry(document, {true, true}, work);
        });
    };
    const auto warm = load().indices.size();
    std::array<double, 10> milliseconds{};
    for (double& elapsed : milliseconds) {
        const auto start = std::chrono::steady_clock::now();
        const auto mesh = load();
        elapsed = std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - start).count();
        CHECK(mesh.indices.size() == warm);
    }
    std::ranges::sort(milliseconds);
    MESSAGE("Native " << model << ", " << std::filesystem::file_size(root / model) << " bytes, " << warm
                      << " corners, median " << (milliseconds[4] + milliseconds[5]) / 2 << " ms");
}

} // namespace

TEST_SUITE("RenderGltfGeometryParity") {
    TEST_CASE("ManagedAndNativeGeometryAndNamedNodesHaveTheSameBits") {
        const auto given = khaoz::test::env_value("KHAOZ_REPOSITORY_ROOT");
        const std::filesystem::path root = given.empty() ? KHAOZ_REPOSITORY_ROOT : given;
        constexpr std::array cases{
            arithmetic_case{"arm-fused", {true, false}},
            arithmetic_case{"sse-fused", {true, true}},
            arithmetic_case{"sse-plain", {false, true}},
        };
        for (const auto& arithmetic : cases)
            compare_geometry(arithmetic, root);

        const auto bench = khaoz::test::env_value("KHAOZ_GLTF_GEOMETRY_BENCH");
        if (!bench.empty())
            measure_geometry(root, bench);
    }
}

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
