#pragma once

#include "map_moved_ground.hpp"

#include "worlddata/common/base64.hpp"
#include "worlddata/map/filled.hpp"
#include "worlddata/map/folder_names.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <tuple>
#include <vector>

namespace khaoz::worlddata::map::test_folder {

/// A patch of level cells, four by four in the lower corner of its slot unless it says otherwise.
struct level_patch {
    std::int32_t slot_x = 0;
    std::int32_t slot_z = 0;
    std::size_t min_x = 0;
    std::size_t min_z = 0;
    std::size_t width = 4;
    std::size_t depth = 4;
};

/// A floor of a made-up map. Its rows run to the south, so the slot 0, 0 lies in the square 0, -1.
struct made_floor {
    std::string id;
    /// The floor that it paints, or nothing for a floor to stand on.
    std::string paints{};
    std::vector<level_patch> patches{};
    std::optional<effective_transform> pose{};
    /// The floor whose patch in the slot 0, 0 has the parent room of its indoor span, or nothing without a span.
    std::string room_on{};
    std::int32_t cell_metres = 1;
    std::int32_t cells_in_a_metre = 1;
};

inline std::string level_text(const std::string& key, const level_patch& patch, std::byte ground,
                              std::string_view records) {
    const auto text = [](const std::vector<std::byte>& bytes) { return "\"" + encode_base64(bytes) + "\""; };
    const auto count = patch.width * patch.depth;
    std::vector<std::byte> cells(count * 8), presence((count + 63) / 64 * 8);
    for (std::size_t at = 0; at < count; ++at) {
        cells[at * 8] = ground;
        presence[at / 8] |= std::byte{1} << (at % 8);
    }
    return "{\"key\":" + key + R"(,"cellMinX":)" + std::to_string(patch.min_x) + R"(,"cellMinZ":)" +
           std::to_string(patch.min_z) + R"(,"width":)" + std::to_string(patch.width) + R"(,"depth":)" +
           std::to_string(patch.depth) +
           ",\"heights\":" + text(std::vector<std::byte>((patch.width + 1) * (patch.depth + 1) * 4)) +
           ",\"cells\":" + text(cells) + ",\"presence\":" + text(presence) +
           R"(,"cornerDependencies":[],"edgeSubdivisions":[],"records":[)" + std::string(records) + "]}";
}

inline std::string floor_text(const made_floor& floor) {
    auto text = R"({"id":")" + floor.id + R"(","frame":{"cellUnitMetres":{"numerator":)" +
                std::to_string(floor.cell_metres) + R"(,"denominator":)" + std::to_string(floor.cells_in_a_metre) +
                R"(},"heightUnitMetres":{"numerator":1,"denominator":100},"rowDirection":"NegativeZ",)"
                R"("datum":"WorldY0"},"role":")" +
                (floor.paints.empty() ? "SupportFloor" : "PaintOverride") + R"(","presencePolicy":"Native")";
    if (!floor.paints.empty())
        text.append(R"(,"paintTargetSurfaceId":")").append(floor.paints).append("\"");
    if (!floor.room_on.empty())
        text.append(R"(,"indoorSpan":{"id":"span-of-)")
            .append(floor.id)
            .append(R"(","parentSpace":{"id":"room-on-)")
            .append(floor.room_on)
            .append(R"(","anchor":)")
            .append(patch_key(floor.room_on, 0, 0))
            .append(R"(},"lowerOffsetUnits":0,"upperOffsetUnits":300,"domainTags":[]})");
    return text.append(R"(,"semanticSha256":""})");
}

/// River without any ground and without water.
inline std::string bare_river() {
    auto map = canonical_line(read_bytes("fixtures/map/maps/river/whole.json"));
    map = changed(map, {value_of(map, "surfacePatches"), "[]"});
    map = changed(map, {value_of(map, "surfaces"), "[]"});
    return changed(map, {value_of(value_of(map, "water"), "bodies"), "[]"});
}

/// The map with these floors before its own ones, in this order.
inline std::string with_floors(std::string map, std::span<const made_floor> floors) {
    struct patch_row {
        std::string_view floor;
        std::int32_t slot_x;
        std::int32_t slot_z;
        std::string text;
    };
    std::vector<patch_row> patches;
    std::vector<const made_floor*> moved;
    std::string rows;
    for (const auto& floor : floors) {
        rows.append(rows.empty() ? "" : ",").append(floor_text(floor));
        if (floor.pose)
            moved.push_back(&floor);
        const bool has_room =
            std::ranges::any_of(floors, [&](const made_floor& other) { return other.room_on == floor.id; });
        for (const auto& patch : floor.patches) {
            const bool first = patch.slot_x == 0 && patch.slot_z == 0;
            const auto room = R"({"type":"space","id":"room-on-)" + floor.id +
                              R"(","kind":1,"parent":null,"aliasOf":null,"domainTags":[],"walls":[],"portals":[],)"
                              R"("links":[]})";
            patches.push_back({floor.id, patch.slot_x, patch.slot_z,
                               level_text(patch_key(floor.id, patch.slot_x, patch.slot_z), patch,
                                          floor.paints.empty() ? std::byte{1} : std::byte{3},
                                          has_room && first ? std::string_view(room) : std::string_view())});
        }
    }
    std::ranges::sort(patches, [](const patch_row& a, const patch_row& b) {
        if (a.floor != b.floor)
            return ordinal_less{}(a.floor, b.floor);
        return std::tie(a.slot_x, a.slot_z) < std::tie(b.slot_x, b.slot_z);
    });
    std::ranges::sort(moved, ordinal_less{}, &made_floor::id);
    std::string ground, transforms;
    for (const auto& patch : patches)
        ground.append(ground.empty() ? "" : ",").append(patch.text);
    for (const auto* floor : moved)
        transforms.append(transforms.empty() ? "" : ",")
            .append(transform_row("Surface", floor->id, filled(floor->pose)));
    map = with_rows(std::move(map), {"surfaces", rows});
    if (!ground.empty())
        map = with_rows(std::move(map), {"surfacePatches", ground});
    if (transforms.empty())
        return map;
    if (map.find(R"("nativeResourceTransforms":[)") == std::string::npos)
        map = changed(std::move(map), {R"("supportRecipe":)", R"("nativeResourceTransforms":[],"supportRecipe":)"});
    return with_rows(std::move(map), {"nativeResourceTransforms", transforms});
}

/// The rows of a converted map as write_rows takes them, so that a test can move one of them.
inline std::vector<std::string> lines_of(std::span<const written_file> files) {
    std::vector<std::string> lines;
    for (const auto& file : files) {
        if (file.name.kind == folder_kind::settings)
            lines.push_back("settings\t" + canonical_line(file.text));
        if (file.name.kind != folder_kind::things && file.name.kind != folder_kind::ground)
            continue;
        const auto square = std::to_string(file.name.place.x) + "\t" + std::to_string(file.name.place.z) + "\t";
        for (const auto line : split(file.text, '\n')) {
            if (!line.starts_with("{\"") || line.starts_with(R"({"formatVersion")") || line == R"({"end":true})")
                continue;
            const auto list = line.substr(2, line.find('"', 2) - 2);
            const auto row = line.substr(list.size() + 4, line.size() - list.size() - 5);
            lines.push_back(
                (list == "patch" ? "patch\t" + square : "thing\t" + square + std::string(list) + "\t").append(row));
        }
    }
    return lines;
}

} // namespace khaoz::worlddata::map::test_folder
