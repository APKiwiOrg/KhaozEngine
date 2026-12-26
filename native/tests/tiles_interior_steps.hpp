#pragma once

#include "common/fp_scope.hpp"
#include "khaoz/worlddata/tiles_mesh.hpp"
#include "khaoz/worlddata/tiles_read.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <functional>
#include <limits>
#include <map>
#include <memory>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

/// The five steps of "From the rows to an interior cut" in native/README.md, as a renderer takes them. They read the
/// public headers alone.
namespace khaoz::test::interiors {

namespace tiles = khaoz::worlddata::tiles;

struct planar_point {
    float x, z;
};

struct cut_window {
    planar_point least;
    float cell_metres;
    std::int32_t cells;
};

/// The two corners of a window.
struct window_bounds {
    planar_point least, greatest;
};

inline float lattice_edge(double index, float cell_metres) { return static_cast<float>(index * double{cell_metres}); }

/// The far edge of a window. One that starts on the lattice ends on it.
inline float far_edge(float least, float cell_metres, std::int32_t cells) {
    const double index = std::nearbyint(double{least} / double{cell_metres});
    return lattice_edge(index, cell_metres) == least ? lattice_edge(index + cells, cell_metres)
                                                     : static_cast<float>(double{least} + cells * double{cell_metres});
}

/// Step 1. Nothing for a window that no field can have.
inline std::optional<window_bounds> check_window(const cut_window& window) {
    constexpr std::int32_t most_cells = 4096;
    const auto& [least, cell_metres, cells] = window;
    if (!std::isfinite(least.x) || !std::isfinite(least.z) || !std::isfinite(cell_metres) || cell_metres <= 0.0F ||
        cells < 1 || cells > most_cells)
        return std::nullopt;
    const float extent = cell_metres * static_cast<float>(cells);
    const auto holds = [&](float from) { return std::isfinite(from + extent) && from + extent > from; };
    if (!holds(least.x) || !holds(least.z))
        return std::nullopt;
    return window_bounds{least, {far_edge(least.x, cell_metres, cells), far_edge(least.z, cell_metres, cells)}};
}

/// Edges that only meet count as well.
inline bool touches(const tiles::tile_sides& sides, const window_bounds& window) {
    return sides.west_x <= window.greatest.x && sides.east_x >= window.least.x && sides.north_z <= window.greatest.z &&
           sides.south_z >= window.least.z;
}

/// The code units of a text. An absent one is empty.
inline std::u16string units_of(const tiles::world_interiors& interiors, const tiles::text_range& range) {
    std::u16string units;
    for (std::uint32_t at = 0; at < range.length_bytes; at += 2) {
        const auto low = interiors.text_utf16le[std::size_t{range.offset_bytes} + at];
        const auto high = interiors.text_utf16le[std::size_t{range.offset_bytes} + at + 1];
        units.push_back(static_cast<char16_t>(low | (unsigned{high} << 8U)));
    }
    return units;
}

/// Every unit is white space by char.IsWhiteSpace, or there is none.
inline bool is_blank(std::u16string_view units) {
    constexpr std::array<unsigned, 9> single{0x20, 0x85, 0xa0, 0x1680, 0x2028, 0x2029, 0x202f, 0x205f, 0x3000};
    return std::ranges::all_of(units, [&](unsigned unit) {
        return (unit >= 0x09 && unit <= 0x0d) || (unit >= 0x2000 && unit <= 0x200a) ||
               std::ranges::find(single, unit) != single.end();
    });
}

/// Finds the mesh of a key, or nothing.
using mesh_source = std::function<std::optional<tiles::mesh_view>(std::u16string_view)>;

/// One loaded mesh. The field clips its triangles, the encoding and the findings need only the samples.
struct roof_mesh {
    tiles::clearance_mesh mesh;
    tiles::clearance_samples samples;
};

/// The mesh of one roof, none for an unreadable one, and its highest point in world metres, or not a number for a roof
/// whose matrix is broken.
struct sampled_roof {
    std::shared_ptr<const roof_mesh> source;
    float highest_y = 0.0F;
};

/// Step 2. One element per roof. It asks the source for each key once in every collection.
inline std::vector<sampled_roof> sample_roofs(const fp::FpScope& scope, const tiles::world_interiors& interiors,
                                              float cell_metres, const mesh_source& meshes) {
    const auto load = [&](std::u16string_view key) -> std::shared_ptr<const roof_mesh> {
        const auto found = is_blank(key) ? std::nullopt : meshes(key);
        auto checked = found ? tiles::validate_mesh(scope, *found) : tiles::mesh_result{};
        if (!checked.mesh)
            return nullptr;
        auto sampled = tiles::sample_mesh(scope, *checked.mesh, cell_metres / 2.0F);
        if (!sampled.samples)
            return nullptr;
        return std::make_shared<const roof_mesh>(roof_mesh{std::move(*checked.mesh), std::move(*sampled.samples)});
    };
    std::map<std::u16string, std::shared_ptr<const roof_mesh>> loaded;
    std::vector<sampled_roof> roofs;
    for (const auto& row : interiors.roofs) {
        const auto key = units_of(interiors, row.mesh);
        const auto [entry, is_new] = loaded.try_emplace(key);
        if (is_new)
            entry->second = load(key);
        auto& roof = roofs.emplace_back(sampled_roof{entry->second});
        const bool is_placed = std::ranges::all_of(row.local_to_world.rows, [](const auto& values) {
            return std::ranges::all_of(values, [](float value) { return std::isfinite(value); });
        });
        if (roof.source)
            roof.highest_y = is_placed ? std::ranges::max(roof.source->samples.points, {}, &tiles::vec3::y).y +
                                             row.local_to_world.rows[3][1]
                                       : std::numeric_limits<float>::quiet_NaN();
    }
    return roofs;
}

struct height_encoding {
    float base_y, step_y;
};

/// A room that no height field can hold.
inline bool is_broken(const tiles::interior_volume& room) {
    return room.ceiling_y_metres < room.floor_y_metres || room.sides.west_x == room.sides.east_x ||
           room.sides.north_z == room.sides.south_z;
}

/// The rooms of the world that step 3 leaves out, for the log. They are elements of the volumes.
inline std::vector<std::uint32_t> broken_rooms(const tiles::world_interiors& interiors) {
    std::vector<std::uint32_t> broken;
    for (std::uint32_t at = 0; at < interiors.volumes.size(); ++at)
        if (is_broken(interiors.volumes[at]))
            broken.push_back(at);
    return broken;
}

/// The readable roofs of a room, in their order.
inline std::vector<std::uint32_t> readable_roofs(const tiles::world_interiors& interiors,
                                                 const tiles::interior_volume& room,
                                                 const std::vector<sampled_roof>& roofs) {
    std::vector<std::uint32_t> readable;
    for (const auto roof : interiors.roof_references.subspan(room.roof_offset, room.roof_count))
        if (roofs.at(roof).source)
            readable.push_back(roof);
    return readable;
}

/// Step 3. It looks at every room of the world, near the window or not. Nothing for heights that have no encoding.
inline std::optional<height_encoding> encode_heights(const tiles::world_interiors& interiors,
                                                     const std::vector<sampled_roof>& roofs) {
    constexpr float finest = 0.01F, last_step = 65535.0F;
    constexpr double finest_range = 655.35, coarse_steps = 65534.0;
    std::optional<float> lowest, highest;
    for (const auto& room : interiors.volumes) {
        if (is_broken(room))
            continue;
        // std::max drops a value that is not a number when it comes second.
        float top = room.ceiling_y_metres;
        bool is_finite = std::isfinite(room.floor_y_metres) && std::isfinite(top);
        for (const auto roof : readable_roofs(interiors, room, roofs)) {
            is_finite = is_finite && std::isfinite(roofs.at(roof).highest_y);
            top = std::max(top, roofs.at(roof).highest_y);
        }
        if (!is_finite)
            return std::nullopt;
        lowest = std::min(lowest.value_or(room.floor_y_metres), room.floor_y_metres);
        highest = std::max(highest.value_or(top), top);
    }
    const float base = lowest.value_or(0.0F), top = highest.value_or(0.0F);
    const double range = double{top} - double{base};
    const float step = range <= finest_range ? finest : static_cast<float>(range / coarse_steps);
    if (top < base || !std::isfinite(base + last_step * step))
        return std::nullopt;
    return height_encoding{base, step};
}

/// One room that the window touches, with elements of the product's roofs.
struct cut_room {
    /// Southwest, southeast, northeast, northwest.
    std::array<planar_point, 4> outline;
    float floor_y, ceiling_y;
    std::vector<std::uint32_t> roofs;
};

/// Step 4. The rooms that touch the window, in their order.
inline std::vector<cut_room> cut_rooms(const tiles::world_interiors& interiors, const std::vector<sampled_roof>& roofs,
                                       const window_bounds& window) {
    std::vector<cut_room> rooms;
    for (const auto& room : interiors.volumes) {
        const auto& [west, east, north, south] = room.sides;
        if (!is_broken(room) && touches(room.sides, window))
            rooms.push_back({{{{west, south}, {east, south}, {east, north}, {west, north}}},
                             room.floor_y_metres,
                             room.ceiling_y_metres,
                             readable_roofs(interiors, room, roofs)});
    }
    return rooms;
}

enum class finding_kind : std::uint8_t { inner_edge, diagonal_wall, roof_mesh, coarse_step };

/// A coarse step names no object.
struct finding {
    finding_kind kind;
    std::int64_t object_id = 0;
    tiles::text_range archetype_key{};
    tiles::tile_coord tile{};
};

/// Step 5. What a renderer reports, in this order.
inline std::vector<finding> report(const tiles::world_interiors& interiors, const std::vector<sampled_roof>& roofs,
                                   const window_bounds& window, const height_encoding& encoding) {
    constexpr float finest = 0.01F;
    std::vector<finding> found;
    for (const auto& wall : interiors.unsafe_walls)
        if (touches(wall.sides, window))
            found.push_back({wall.reason == tiles::unsafe_wall_reason::DiagonalWall ? finding_kind::diagonal_wall
                                                                                    : finding_kind::inner_edge,
                             wall.object_id, wall.archetype_key, wall.tile});
    std::vector<std::pair<bool, std::u16string>> named;
    for (std::size_t i = 0; i < interiors.roofs.size(); ++i) {
        const auto& row = interiors.roofs[i];
        // The touch comes first, or a distant roof hides a near one of the same archetype.
        if (roofs.at(i).source || !touches(row.sides, window))
            continue;
        const std::pair id{row.archetype_id.present, units_of(interiors, row.archetype_id)};
        if (std::ranges::find(named, id) != named.end())
            continue;
        named.push_back(id);
        found.push_back({finding_kind::roof_mesh, row.object_id, row.archetype_key, row.anchor_tile});
    }
    if (encoding.step_y > finest)
        found.push_back({finding_kind::coarse_step});
    return found;
}

/// Everything that the height field of one window is made from.
struct interior_cut {
    std::vector<sampled_roof> roofs;
    height_encoding encoding;
    std::vector<cut_room> rooms;
    std::vector<finding> findings;
    std::vector<std::uint32_t> broken;
};

/// The five steps in order. Nothing for a window or for heights that have no field.
inline std::optional<interior_cut> cut_interiors(const fp::FpScope& scope, const tiles::world_interiors& interiors,
                                                 const cut_window& window, const mesh_source& meshes) {
    const auto bounds = check_window(window);
    if (!bounds)
        return std::nullopt;
    auto roofs = sample_roofs(scope, interiors, window.cell_metres, meshes);
    const auto encoding = encode_heights(interiors, roofs);
    if (!encoding)
        return std::nullopt;
    auto rooms = cut_rooms(interiors, roofs, *bounds);
    auto findings = report(interiors, roofs, *bounds, *encoding);
    return interior_cut{std::move(roofs), *encoding, std::move(rooms), std::move(findings), broken_rooms(interiors)};
}

} // namespace khaoz::test::interiors
