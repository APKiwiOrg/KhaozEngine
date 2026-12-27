#pragma once

#include "common/matrix_inverse.hpp"
#include "environment.hpp"
#include "render/gltf/document.hpp"
#include "render/gltf/limits.hpp"
#include "render/gltf/work.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <charconv>
#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <iterator>
#include <set>
#include <span>
#include <sstream>
#include <string>
#include <string_view>
#include <system_error>
#include <utility>
#include <vector>

namespace khaoz::test::gltf {

using namespace khaoz::render::gltf;

template <std::size_t Digits> std::string hexadecimal(std::uint64_t value) {
    char text[16];
    const auto end = std::to_chars(std::begin(text), std::end(text), value, 16).ptr;
    const std::string result(std::begin(text), end);
    return std::string(Digits - result.size(), '0') + result;
}

inline std::string read_text(const std::filesystem::path& path) {
    std::ifstream stream(path, std::ios::binary);
    INFO(path.string());
    REQUIRE(stream.good());
    return {std::istreambuf_iterator<char>(stream), std::istreambuf_iterator<char>()};
}

// Reads nothing of a file that is longer than the reader allows.
inline std::vector<std::byte> read_file(const std::filesystem::path& path, std::uint64_t most) {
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

inline std::vector<std::string> lines_of(const std::string& text) {
    std::vector<std::string> lines;
    std::istringstream stream(text);
    for (std::string line; std::getline(stream, line);) {
        if (line.ends_with('\r'))
            line.pop_back();
        lines.push_back(line);
    }
    return lines;
}

inline constexpr std::uint64_t fnv_start = 14695981039346656037ULL;

inline std::uint64_t hash_bytes(std::span<const std::byte> bytes, std::uint64_t hash = fnv_start) {
    for (const std::byte value : bytes)
        hash = (hash ^ std::to_integer<std::uint64_t>(value)) * 1099511628211ULL;
    return hash;
}

struct arithmetic_case {
    std::string_view tag;
    khaoz::fp::runtime_math math;
};

inline constexpr std::array arithmetic_forms{
    arithmetic_case{"arm-fused", {true, false}},
    arithmetic_case{"sse-fused", {true, true}},
    arithmetic_case{"sse-plain", {false, true}},
};

inline std::filesystem::path repository_root() {
    const auto given = khaoz::test::env_value("KHAOZ_REPOSITORY_ROOT");
    return given.empty() ? KHAOZ_REPOSITORY_ROOT : given;
}

inline constexpr char repository_list[] = "fixtures/gltf/repository-models.txt";

// The models of the repository that the committed lists name.
inline std::set<std::string> repository_models() {
    std::set<std::string> models;
    for (const auto& row : lines_of(read_text(repository_list))) {
        if (row.starts_with("model "))
            REQUIRE(models.insert(row.substr(6)).second);
    }
    REQUIRE(models.size() == 24);
    return models;
}

inline bool has_repository_models(const std::filesystem::path& root, const std::set<std::string>& models) {
    return std::ranges::any_of(models, [&](const auto& path) { return std::filesystem::exists(root / path); });
}

} // namespace khaoz::test::gltf
