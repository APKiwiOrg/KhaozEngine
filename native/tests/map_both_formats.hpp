#pragma once

#include "map_folder_checks.hpp"
#include "map_loose_pieces.hpp"
#include "map_moved_ground.hpp"
#include "map_open_folder.hpp"
#include "map_page_trace.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "map_wide_ground.hpp"

#include "worlddata/map/filled.hpp"
#include "worlddata/map/folder_convert.hpp"
#include "worlddata/map/folder_scene_source.hpp"
#include "worlddata/map/scene_demand.hpp"
#include "worlddata/map/scene_generation.hpp"
#include "worlddata/map/verified_assets.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cmath>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <map>
#include <memory>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map::test_folder {

constexpr std::array all_roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
constexpr std::uint64_t plenty = std::uint64_t{1} << 30U;

/// A map of format 9 with each outline of a room in the patch of its cells. The converter moves one that stands in
/// another patch, and that is the only change that it makes.
inline std::string with_outlines_at_home(const std::string& whole) {
    const auto patches = canonical_items(value_of(whole, "surfacePatches"));
    std::map<std::string_view, std::vector<std::string_view>> records;
    bool any = false;
    for (const auto patch : patches)
        for (const auto record : canonical_items(value_of(patch, "records"))) {
            const auto key = value_of(patch, "key");
            const auto home = value_of(record, "type") == R"("footprint")" ? value_of(record, "lattice") : key;
            any = any || home != key;
            records[home].push_back(record);
        }
    if (!any)
        return whole;
    std::string text;
    for (const auto patch : patches) {
        auto& rows = records[value_of(patch, "key")];
        std::ranges::sort(
            rows, [](auto a, auto b) { return canonical_order(a, b) < 0; },
            [](std::string_view row) { return value_of(row, "id"); });
        const auto old = value_of(patch, "records");
        text.append(text.empty() ? "" : ",").append(patch.substr(0, patch.size() - old.size() - 1)).append("[");
        for (const auto row : rows)
            text.append(row == rows.front() ? "" : ",").append(row);
        text.append("]}");
        REQUIRE(patch.ends_with(std::string(old).append("}")));
    }
    return changed(whole, {value_of(whole, "surfacePatches"), "[" + text + "]"});
}

inline std::string reason_text(const refusal& detail) {
    std::string text(std::to_string(static_cast<int>(detail.reason)));
    for (const auto part : {detail.field_path().view(), detail.entity_id().view()})
        text.append(" ").append(part);
    return text;
}

/// One map in both formats.
class both_formats {
  public:
    explicit both_formats(std::string_view name)
        : both_formats(opened_at_home(name), path("fixtures/map/format-10/", name, ""), name) {}
    explicit both_formats(const wide_ground& made)
        : both_formats(open_map::from_file(made.nine()), made.ten(), "river") {}
    explicit both_formats(const moved_ground& made)
        : both_formats(open_map::from_file(made.nine()), made.ten(), "river") {}
    /// A made-up map of format 9 in one file with its outlines at home, and the folder that the converter makes of the
    /// map as it was in an empty place.
    both_formats(const std::string& whole, const std::filesystem::path& place,
                 const std::shared_ptr<const verified_assets>& models)
        : both_formats(open_map::from_memory(with_outlines_at_home(canonical_line(with_floor_digests(whole)))),
                       converted(with_floor_digests(whole), place, models), models) {}
    both_formats(open_map_result opened, std::string place, std::string_view models)
        : both_formats(std::move(opened), std::move(place), models_of(models)) {}
    both_formats(open_map_result opened, std::string place, std::shared_ptr<const verified_assets> models)
        : map(map_trace::opened(std::move(opened))), folder(std::move(place)), assets(std::move(models)) {
        auto captured = scene_generation::capture(*map, assets);
        if (const auto* failure = std::get_if<scene_capture_failure>(&captured); failure && failure->detail)
            FAIL("reason " << static_cast<int>(failure->detail->reason));
        REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(captured));
        nine = std::get<std::shared_ptr<const scene_generation>>(std::move(captured));
    }

    /// A source of its own, because a window of a folder has one.
    [[nodiscard]] std::shared_ptr<const folder_scene_source> ten(std::uint64_t limit = plenty) const {
        auto opened = folder_scene_source::open(folder, assets, limit);
        if (const auto* failure = std::get_if<folder_failure>(&opened))
            FAIL(describe(*failure));
        return std::get<std::shared_ptr<const folder_scene_source>>(std::move(opened));
    }

    std::unique_ptr<open_map> map;
    std::string folder;
    std::shared_ptr<const verified_assets> assets;
    std::shared_ptr<const scene_generation> nine;

    static open_map_result opened_at_home(std::string_view name) {
        const auto whole = canonical_line(read_bytes(path("fixtures/map/maps/", name, "/whole.json")));
        const auto at_home = with_outlines_at_home(whole);
        return at_home == whole ? open_map::from_folder(path("fixtures/map/maps/", name, "/tiled"))
                                : open_map::from_memory(at_home);
    }
    static std::string converted(const std::string& whole, const std::filesystem::path& place,
                                 const std::shared_ptr<const verified_assets>& models) {
        const auto opened = open_map::from_memory(whole);
        REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
        folder_budget budget;
        const auto answer =
            convert_folder(*std::get<std::unique_ptr<open_map>>(opened), models, budget, convert_work::write_only);
        if (const auto* failure = std::get_if<convert_failure>(&answer))
            FAIL("converter fault " << static_cast<int>(failure->fault) << ": " << std::string(failure->name())
                                    << (failure->cause ? ", reason " + reason_text(*failure->cause) : std::string()));
        std::filesystem::create_directories(place / "pages");
        std::filesystem::create_directory(place / "pieces");
        for (const auto& file : std::get<converted_folder>(answer).files) {
            const auto name = folder_path(file.name);
            REQUIRE(name.has_value());
            std::ofstream(place / filled(name), std::ios::binary) << file.text;
        }
        const auto text = place.u8string();
        return {text.begin(), text.end()};
    }
    static std::string path(std::string_view before, std::string_view name, std::string_view after) {
        return std::string(before).append(name).append(after);
    }
};

struct stored_window {
    std::string_view file;
    std::string_view label;
};

/// The map in front of a window that a test of format 9 stores.
inline std::string map_of_window(const stored_window& window) {
    const auto table = read_bytes(std::string(window.file));
    std::string_view stored;
    for (const auto line : split(table, '\n')) {
        if (line.starts_with("M\t"))
            stored = line;
        else if (line.starts_with("W\t") && map_prefab_inventory_trace::columns<51>(line, '\t')[2] == window.label)
            return canonical_line(map_prefab_inventory_trace::columns<3>(stored, '\t')[2]);
    }
    FAIL("no window " << window.label);
    return {};
}

struct ground_box {
    double min_x;
    double min_z;
    double max_x;
    double max_z;
};

inline scene_scope scope_of(const ground_box& box, scene_channels channels = scene_channels::terrain) {
    constexpr double frame = 128;
    const membership_frame middle{static_cast<std::int16_t>(std::floor((box.min_x + box.max_x) / 2 / frame)),
                                  static_cast<std::int16_t>(std::floor((box.min_z + box.max_z) / 2 / frame))};
    const auto x = [&](double metres) { return static_cast<float>(metres - middle.x * frame); };
    const auto z = [&](double metres) { return static_cast<float>(metres - middle.z * frame); };
    return {{middle, {x(box.min_x), z(box.min_z)}, {x(box.max_x), z(box.max_z)}, {}, {}, all_roles, {}, {}},
            {box.min_x, -64, box.min_z, box.max_x, 64, box.max_z},
            channels};
}

} // namespace khaoz::worlddata::map::test_folder
