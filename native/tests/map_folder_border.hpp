#pragma once

#include "map_folder_checks.hpp"
#include "map_folder_rows.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <bit>
#include <charconv>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <limits>
#include <map>
#include <memory>
#include <set>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map::test_folder {

inline double number_of_bits(std::string_view text) {
    std::uint64_t bits = 0;
    const auto read = std::from_chars(text.data(), text.data() + text.size(), bits, 16);
    REQUIRE(read.ec == std::errc{});
    return std::bit_cast<double>(bits);
}

/// The points of a thing in the world.
struct world_points {
    double min_x = std::numeric_limits<double>::infinity();
    double min_z = std::numeric_limits<double>::infinity();
    double max_x = -std::numeric_limits<double>::infinity();
    double max_z = -std::numeric_limits<double>::infinity();

    void add(double x, double z) {
        min_x = std::min(min_x, x);
        min_z = std::min(min_z, z);
        max_x = std::max(max_x, x);
        max_z = std::max(max_z, z);
    }
    /// A record of the map touches every square that is less than a centimetre away. For anything else the upper end
    /// does not count.
    [[nodiscard]] std::vector<place> squares(bool record) const {
        const auto range = [record](double low, double high) {
            const auto first = record ? std::ceil(std::floor(100 * low) / 6'400) - 1 : std::floor(low / 64);
            const auto last = record ? std::floor(std::ceil(100 * high) / 6'400) : std::ceil(high / 64) - 1;
            return std::pair{static_cast<std::int32_t>(first), static_cast<std::int32_t>(last)};
        };
        const auto [first_x, last_x] = range(min_x, max_x);
        const auto [first_z, last_z] = range(min_z, max_z);
        std::vector<place> found;
        for (auto z = first_z; z <= last_z; ++z)
            for (auto x = first_x; x <= last_x; ++x)
                found.emplace_back(x, z);
        return found;
    }
};

/// The made-up map of MapFolderBorderTraceTests, in which things reach over x = 0, where two regions meet, and what
/// format 9 says about it.
class border_map {
  public:
    /// The things of the square (0, -1), where nearly all of them stand.
    static constexpr std::string_view things_file = "pieces/s_0_-1.things.jsonl";

    border_map() {
        const auto lines = split(text_, '\n');
        write_rows(folder, lines);
        for (const auto line : lines) {
            const auto cells = split(line, '\t');
            const auto kind = cells.front();
            if (kind == "settings") {
                continue;
            } else if (kind == "thing") {
                add_home(cells[3], {number(cells[1]), number(cells[2])}, cells[4]);
            } else if (kind == "brought") {
                brought.emplace_back(cells[2]);
            } else if (kind == "patch") {
                add_patch({number(cells[1]), number(cells[2])}, cells[3]);
            } else if (kind == "asset") {
                assets.emplace(cells[1]);
            } else if (kind == "marker") {
                markers.emplace(cells[1]);
            } else if (kind == "window") {
                touched.emplace(place{number(cells[1]), number(cells[2])}, cells[3]);
            } else {
                REQUIRE(kind == "point");
                points[std::string(cells[1] == "instance" ? "Prefab:" : "Record:").append(cells[2])].add(
                    number_of_bits(cells[3]), number_of_bits(cells[4]));
            }
        }
    }

    [[nodiscard]] folder_answer<written_files> pages() const { return pages(models); }
    [[nodiscard]] folder_answer<written_files> pages(const std::shared_ptr<const verified_assets>& of_models) const {
        return pages_of(folder.path(""), of_models);
    }
    void write_all_pages() const { write_all_pages(models); }
    void write_all_pages(const std::shared_ptr<const verified_assets>& of_models) const {
        const auto written = pages(of_models);
        if (const auto* failure = std::get_if<folder_failure>(&written))
            FAIL(describe(*failure));
        for (const auto& file : std::get<written_files>(written))
            folder.write({folder_path(file.name).value_or(""), file.text});
    }

    const map_copy folder{"yard"};
    const std::shared_ptr<const verified_assets> models = models_of("yard");
    std::set<std::string, std::less<>> assets;
    std::set<std::string, std::less<>> markers;
    /// The squares of a thing whose own box touches them.
    std::set<std::pair<place, std::string>> touched;
    std::map<std::string, world_points, std::less<>> points;
    /// The squares of everything that can reach into another one, by the names that format 9 has for them.
    std::map<std::string, place, std::less<>> homes;
    /// The records by their names.
    std::map<std::string, std::string_view, std::less<>> records;
    /// The names of the children of all buildings, as format 9 has made them.
    std::vector<std::string> children;
    /// The names in the world of what the model of the stage brings.
    std::vector<std::string> brought;

  private:
    void add_home(std::string_view list, place at, std::string_view row) {
        const std::map<std::string_view, std::string_view> scene_names{
            {"placement", "Placement:"}, {"instance", "Prefab:"}, {"light", "Light:"}, {"water", "WaterBody:"}};
        if (const auto name = scene_names.find(list); name != scene_names.end())
            homes[std::string(name->second).append(canonical_decoded(value_of(row, "id")))] = at;
        if (list == "instance")
            for (const auto binding : canonical_items(value_of(value_of(row, "bindings"), "entries")))
                children.push_back(canonical_decoded(value_of(binding, "worldId")));
    }
    void add_patch(place at, std::string_view row) {
        const canonical_object patch(row), key(patch.at("key"));
        std::string name("Patch:[");
        name.append(key.at("surfaceId")).append(",").append(key.at("slotX")).append(",").append(key.at("slotZ"));
        homes[name.append("]")] = at;
        for (const auto record : canonical_items(patch.at("records"))) {
            const auto id = canonical_decoded(value_of(record, "id"));
            homes["Record:" + id] = at;
            records[id] = record;
        }
    }

    std::string text_ = read_bytes("fixtures/map/folder-border.tsv");
};

} // namespace khaoz::worlddata::map::test_folder
