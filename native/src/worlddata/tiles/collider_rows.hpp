#pragma once

#include "ground_mesh.hpp"
#include "placement.hpp"
#include "worlddata/common/sha256.hpp"

#include <cstddef>
#include <cstdint>
#include <optional>
#include <vector>

namespace khaoz::worlddata::tiles {

enum class static_collider_kind : std::uint8_t {
    ground = KHAOZ_TILES_COLLIDER_GROUND,
    wall = KHAOZ_TILES_COLLIDER_WALL,
    blocked = KHAOZ_TILES_COLLIDER_BLOCKED,
    object = KHAOZ_TILES_COLLIDER_OBJECT,
    walk_surface = KHAOZ_TILES_COLLIDER_WALK_SURFACE
};

struct collider_options {
    float wall_thickness, blocked_height, deck_thickness;
};

struct collider_bounds {
    vec3 min, max;
};

struct static_collider {
    static_collider_kind kind;
    region_coord region;
    std::int64_t object_id;
    tile_coord tile;
    vec3 centre, half_extents;
    quat orientation;
    collider_bounds bounds;
    std::size_t mesh;
};

struct missing_collider_height {
    collision_kind kind;
    text_ref archetype_id;
    object_ref object;
};

struct collider_list {
    std::vector<static_collider> rows;
    std::vector<ground_mesh> meshes;
    digest256 hash;
    std::optional<missing_collider_height> missing_height;
};

struct collider_list_size {
    std::uint64_t rows, points;
};

[[nodiscard]] collider_list_size count_colliders(const version& world);

[[nodiscard]] collider_list build_colliders(const fp::FpScope& scope, const version& world, collider_options options,
                                            product_outcome& outcome);

} // namespace khaoz::worlddata::tiles
