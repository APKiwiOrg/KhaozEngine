#pragma once

#include "worlddata/common/base64.hpp"
#include "worlddata/map/canonical_text.hpp"
#include "worlddata/map/folder_rows.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <charconv>
#include <cmath>
#include <deque>
#include <filesystem>
#include <fstream>
#include <iterator>
#include <map>
#include <optional>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map::test_folder {

inline std::string read_bytes(const std::filesystem::path& path) {
    std::ifstream file(path, std::ios::binary);
    REQUIRE(file.is_open());
    return {std::istreambuf_iterator<char>(file), std::istreambuf_iterator<char>()};
}

inline std::vector<std::string_view> split(std::string_view text, char mark) {
    std::vector<std::string_view> parts;
    while (!text.empty()) {
        const auto end = std::min(text.find(mark), text.size());
        if (end != 0)
            parts.push_back(text.substr(0, end));
        text.remove_prefix(std::min(end + 1, text.size()));
    }
    return parts;
}

/// The names of the public maps of format 9. Each of them has its files of format 10 beside it.
inline std::vector<std::string> public_maps() {
    std::vector<std::string> names;
    for (const auto& entry : std::filesystem::directory_iterator("fixtures/map/maps"))
        if (std::filesystem::exists(entry.path() / "whole.json"))
            names.push_back(entry.path().filename().string());
    std::ranges::sort(names);
    REQUIRE_FALSE(names.empty());
    return names;
}

inline std::int32_t number(std::string_view text) {
    std::int32_t value = 0;
    const auto read = std::from_chars(text.data(), text.data() + text.size(), value);
    REQUIRE(read.ec == std::errc{});
    return value;
}

using place = std::pair<std::int32_t, std::int32_t>;

/// A map in format 10 as its files hold it, read without a single check.
struct map_files {
    explicit map_files(std::string_view name) : folder(std::filesystem::path("fixtures/map/format-10") / name) {
        settings_line = canonical_line(read_bytes(folder / "map.json"));
        const canonical_object settings(settings_line);
        surfaces = canonical_items(settings.at("surfaces"));
        std::vector<std::filesystem::path> paths;
        for (const auto& entry : std::filesystem::directory_iterator(folder / "pieces"))
            paths.push_back(entry.path());
        std::ranges::sort(paths);
        for (const auto& path : paths)
            read_piece(path, settings);
    }

    /// The rows of a file between its head and its end line.
    [[nodiscard]] std::vector<std::string_view> rows(const std::filesystem::path& path) {
        auto lines = split(texts.emplace_back(read_bytes(path)), '\n');
        REQUIRE(lines.size() >= 2);
        REQUIRE(lines.back() == R"({"end":true})");
        return {lines.begin() + 1, lines.end() - 1};
    }

    std::filesystem::path folder;
    std::deque<std::string> texts;
    std::string settings_line;
    std::vector<std::string_view> surfaces;
    std::map<place, square_rows> squares;

  private:
    void read_piece(const std::filesystem::path& path, const canonical_object& settings) {
        const auto lines = rows(path);
        const canonical_object head(split(texts.back(), '\n').front());
        const place at{number(head.at("x")), number(head.at("z"))};
        if (head.at("piece") == R"("plants")")
            return read_plants(lines, number(head.at("layer")), settings);
        auto& square = squares[at];
        for (const auto line : lines) {
            const canonical_object row(line);
            REQUIRE(row.members().size() == 1);
            const auto& [name, value] = row.members().front();
            const auto list = std::ranges::find(thing_list_names, name);
            if (list == thing_list_names.end())
                square.patches.push_back(value);
            else
                square.things[static_cast<std::size_t>(list - thing_list_names.begin())].push_back(value);
        }
    }

    void read_plants(const std::vector<std::string_view>& lines, std::int32_t number_of_layer,
                     const canonical_object& settings) {
        const canonical_object foliage(settings.at("foliage"));
        const auto layers = canonical_items(foliage.at("layers"));
        const auto found = std::ranges::find_if(layers, [&](std::string_view layer) {
            return number(canonical_object(layer).at("number")) == number_of_layer;
        });
        REQUIRE(found != layers.end());
        const canonical_object layer(*found);
        const auto square_of = [&](std::string_view origin, std::int32_t chunk) {
            const auto step = 32.0 * std::stof(std::string(layer.at("cellSize")));
            const auto corner = static_cast<float>(std::stof(std::string(layer.at(origin))) + chunk * step);
            return static_cast<std::int32_t>(std::floor(corner / 64));
        };
        for (const auto line : lines) {
            const canonical_object chunk(canonical_object(line).at("chunk"));
            const auto x = number(chunk.at("x")), z = number(chunk.at("z"));
            std::vector<std::byte> density;
            REQUIRE(decode_base64(canonical_inside(chunk.at("density")), density));
            squares[{square_of("originX", x), square_of("originZ", z)}].chunks.push_back(
                {number_of_layer, x, z, sha256(density)});
        }
    }
};

inline std::string_view value_of(std::string_view object, std::string_view name) {
    return canonical_object(object).at(name);
}

} // namespace khaoz::worlddata::map::test_folder
