#pragma once

#include "common/fp_scope.hpp"
#include "khaoz/khaoz_producers.h"
#include "khaoz/worlddata/tiles_mesh.hpp"
#include "tile_interior_raster.hpp"

#include <cstdint>
#include <optional>
#include <span>
#include <string>
#include <vector>

namespace khaoz::render::producers {

/// The mesh keys that the roofs name, each once and in the order of their first roof.
struct roof_mesh_names {
    std::vector<std::u16string> names;
    /// For each roof the element of names that it uses.
    std::vector<std::uint32_t> of_roof;
};
[[nodiscard]] roof_mesh_names name_roof_meshes(const worlddata::tiles::world_interiors& interiors);

/// The geometry that the host read for one name. No index means that it could not read the mesh.
struct host_mesh {
    std::vector<worlddata::tiles::vec3> positions;
    std::span<const std::int32_t> indices;
};

/// Everything of an interior field but its texels, with the rows that the host logs.
struct interior_plan {
    interior_encoding encoding{};
    /// The rooms that touch the window.
    std::vector<interior_room> rooms;
    std::vector<std::uint32_t> room_roofs;
    /// The checked meshes, which the roofs point at.
    std::vector<std::optional<worlddata::tiles::clearance_mesh>> meshes;
    /// Every roof of the world by its number, without a mesh when it could not be read.
    std::vector<placed_roof> roofs;
    std::vector<khaoz_producers_interior_issue> issues;
    std::u16string text;
};

/// TileWorldInteriors.Collect over the whole world and the meshes of names. False when the heights have no encoding.
[[nodiscard]] bool plan_interiors(const fp::FpScope& scope, const worlddata::tiles::world_interiors& interiors,
                                  const roof_mesh_names& names, std::span<const host_mesh> meshes,
                                  const interior_window& window, bool fused_transforms, interior_plan& plan);

} // namespace khaoz::render::producers
