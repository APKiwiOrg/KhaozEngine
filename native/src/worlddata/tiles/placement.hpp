#pragma once

#include "collision_bake.hpp"
#include "product_read.hpp"

#include <cstdint>

namespace khaoz::worlddata::tiles {

/// An object with the archetype that places it, both borrowed. Neither has to come from the version.
struct placement {
    const catalog_archetype& archetype;
    const region_object& object;
};

/// A turn about the vertical axis. It takes the mesh offset (x, z) to (x cos + z sin, z cos - x sin).
struct basis {
    float cos, sin;
};

struct quat {
    float x, y, z, w;
};

using mat4 = world_matrix;

/// Metres on the ground plane.
struct planar_point {
    float x, z;
};

struct placement_pose {
    tile_dimensions rotated_size;
    float yaw_radians;
    basis turn;
    vec3 anchor;
    planar_point local_anchor;
    mat4 local_to_world;
    quat orientation;
};

/// The slot is null when its region is not resident, and the archetype when the key of the object does not resolve.
struct attached_object {
    const region_object* object;
    const catalog_archetype* archetype;
};

inline constexpr float degrees_per_rotation = 90.0F;

/// Negative for a clockwise turn seen from above.
[[nodiscard]] float yaw_of_turn(const fp::FpScope& scope, float turn_degrees) noexcept;
/// The yaw of an instance rotation and the offset of its archetype, which add up in float.
[[nodiscard]] float yaw_radians(const fp::FpScope& scope, std::int32_t rotation, float offset_degrees) noexcept;

/// Exact axes for a whole number of quarter turns below 1e15, otherwise the cosine and sine of the yaw.
[[nodiscard]] basis planar_basis(const fp::FpScope& scope, double turn_degrees, float yaw) noexcept;
/// The axes of an object from its turns and the offset of its archetype.
[[nodiscard]] basis planar_basis(const fp::FpScope& scope, const placement& placed) noexcept;

/// Whether the turn takes each axis exactly onto an axis. An unsnapped one does when its yaw rounds to zero.
[[nodiscard]] bool is_cardinal(const basis& turn) noexcept;

/// The identity for a cardinal turn, because its caller swaps the extents of the box instead of turning it.
[[nodiscard]] quat orientation(const fp::FpScope& scope, float yaw, bool cardinal) noexcept;

/// The unsnapped yaw, even for a quarter turn, and then the translation.
[[nodiscard]] mat4 rotate_then_translate(const fp::FpScope& scope, float yaw, const vec3& translation) noexcept;

/// The centre of the rotated footprint in world metres, without its height.
[[nodiscard]] planar_point world_anchor(const fp::FpScope& scope, const placement& placed, float tile_size) noexcept;

/// The same centre from the origin tile, which is subtracted exactly before anything converts to float.
[[nodiscard]] planar_point local_anchor(const fp::FpScope& scope, const placement& placed, tile_origin origin) noexcept;

/// The world anchor at the bilinear ground height under it.
[[nodiscard]] vec3 anchor(const fp::FpScope& scope, const product_view& view, const placement& placed,
                          product_outcome& outcome);

[[nodiscard]] mat4 local_to_world(const fp::FpScope& scope, const version& snapshot, const placement& placed,
                                  product_outcome& outcome);
/// The same through a view the caller already holds.
[[nodiscard]] mat4 placement_matrix(const fp::FpScope& scope, const product_view& view, const placement& placed,
                                    product_outcome& outcome);

/// Everything at once, with one height read. A failed read leaves the pose clear.
[[nodiscard]] placement_pose place(const fp::FpScope& scope, const version& snapshot, const placement& placed,
                                   tile_origin origin, product_outcome& outcome);

/// The row of place_object for a key that resolves, through a view the caller already holds. A failed read leaves it
/// clear.
[[nodiscard]] object_placement resolved_placement(const fp::FpScope& scope, const product_view& view,
                                                  const placement& placed, tile_origin origin,
                                                  product_outcome& outcome);

/// The view needs its catalog. An empty slot, or one past the end of a resident region, records a failure.
[[nodiscard]] attached_object find_attached(const product_view& view, region_coord region, std::uint32_t slot,
                                            product_outcome& outcome);

} // namespace khaoz::worlddata::tiles
