#include "placement.hpp"

#include "common/fp_scope.hpp"
#include "ground_lattice.hpp"
#include "worlddata/math/portable_math.hpp"

#include <array>
#include <cmath>
#include <cstddef>
#include <numbers>
#include <stdexcept>
#include <string>

namespace khaoz::worlddata::tiles {
namespace {

constexpr float radians_per_degree = std::numbers::pi_v<float> / 180.0F;
constexpr double snapping_limit = 1e15;

/// The axes after each quarter turn. The yaw is minus the turn, so the first one gives a sine of minus one.
constexpr std::array<basis, 4> quarter_turns{{{1.0F, 0.0F}, {0.0F, -1.0F}, {-1.0F, 0.0F}, {0.0F, 1.0F}}};

float yaw_of(const fp::FpScope& scope, const placement& placed) noexcept {
    return yaw_radians(scope, placed.object.rotation, placed.archetype.yaw_offset_degrees);
}

/// The middle of a footprint that starts at a tile, in tiles.
float centre(std::int64_t tile, std::int32_t size) noexcept {
    return static_cast<float>(tile) + static_cast<float>(size) / 2.0F;
}

/// The managed product adds the four scaled rows in order, which decides the zero signs and what an infinity reaches:
/// https://github.com/dotnet/runtime/blob/v10.0.16/src/libraries/System.Private.CoreLib/src/System/Numerics/Vector4.cs
mat4 multiply(const mat4& left, const mat4& right) noexcept {
    mat4 product{};
    for (std::size_t row = 0; row < 4; ++row)
        for (std::size_t column = 0; column < 4; ++column) {
            float sum = right.rows[0][column] * left.rows[row][0];
            for (std::size_t term = 1; term < 4; ++term)
                sum = right.rows[term][column] * left.rows[row][term] + sum;
            product.rows[row][column] = sum;
        }
    return product;
}

} // namespace

float yaw_of_turn(const fp::FpScope&, float turn_degrees) noexcept { return -turn_degrees * radians_per_degree; }

float yaw_radians(const fp::FpScope& scope, std::int32_t rotation, float offset_degrees) noexcept {
    return yaw_of_turn(scope, static_cast<float>(rotation) * degrees_per_rotation + offset_degrees);
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Keeps the degrees before the radians, as in PlanarBasis.
basis planar_basis(const fp::FpScope&, double turn_degrees, float yaw) noexcept {
    const double quarters = turn_degrees / double{degrees_per_rotation};
    if (quarters == std::floor(quarters) && std::abs(quarters) < snapping_limit)
        return quarter_turns[static_cast<std::uint64_t>(static_cast<std::int64_t>(quarters)) % quarter_turns.size()];
    return {math::cosf(yaw), math::sinf(yaw)};
}

basis planar_basis(const fp::FpScope& scope, const placement& placed) noexcept {
    return planar_basis(scope,
                        static_cast<double>(placed.object.rotation) * double{degrees_per_rotation} +
                            double{placed.archetype.yaw_offset_degrees},
                        yaw_of(scope, placed));
}

bool is_cardinal(const basis& turn) noexcept {
    return (turn.cos == 0.0F && std::abs(turn.sin) == 1.0F) || (turn.sin == 0.0F && std::abs(turn.cos) == 1.0F);
}

quat orientation(const fp::FpScope&, float yaw, bool cardinal) noexcept {
    if (cardinal)
        return {0.0F, 0.0F, 0.0F, 1.0F};
    const float half = yaw * 0.5F;
    const float sine = math::sinf(half);
    // The managed quaternion scales a unit vector, which leaves the sign of the sine on its zeros.
    return {0.0F * sine, sine, 0.0F * sine, math::cosf(half)};
}

mat4 rotate_then_translate(const fp::FpScope&, float yaw, const vec3& translation) noexcept {
    const float sine = math::sinf(yaw), cosine = math::cosf(yaw);
    const mat4 rotated{{{{cosine, 0.0F, -sine, 0.0F},
                         {0.0F, 1.0F, 0.0F, 0.0F},
                         {sine, 0.0F, cosine, 0.0F},
                         {0.0F, 0.0F, 0.0F, 1.0F}}}};
    const mat4 moved{{{{1.0F, 0.0F, 0.0F, 0.0F},
                       {0.0F, 1.0F, 0.0F, 0.0F},
                       {0.0F, 0.0F, 1.0F, 0.0F},
                       {translation.x, translation.y, translation.z, 1.0F}}}};
    return multiply(rotated, moved);
}

planar_point world_anchor(const fp::FpScope& scope, const placement& placed, float tile_size) noexcept {
    return local_anchor(scope, placed, {0, 0, tile_size});
}

planar_point local_anchor(const fp::FpScope& scope, const placement& placed, tile_origin origin) noexcept {
    const auto size = rotated_dimensions(placed.archetype, placed.object.rotation);
    return {tile_to_world_x(scope, centre(std::int64_t{placed.object.x} - origin.x, size.x), origin.metres_per_tile),
            tile_to_world_z(scope, centre(std::int64_t{placed.object.z} - origin.z, size.z), origin.metres_per_tile)};
}

vec3 anchor(const fp::FpScope& scope, const product_view& view, const placement& placed, product_outcome& outcome) {
    const auto [x, z] = world_anchor(scope, placed, view.geometry.tile_size);
    const auto height = bilinear_height(scope, view, {x, z, placed.object.plane}, outcome);
    return outcome.failed() ? vec3{} : vec3{x, height.metres, z};
}

mat4 local_to_world(const fp::FpScope& scope, const version& snapshot, const placement& placed,
                    product_outcome& outcome) {
    return placement_matrix(scope, product_view_of(snapshot, product_need::world), placed, outcome);
}

mat4 placement_matrix(const fp::FpScope& scope, const product_view& view, const placement& placed,
                      product_outcome& outcome) {
    const auto at = anchor(scope, view, placed, outcome);
    return outcome.failed() ? mat4{} : rotate_then_translate(scope, yaw_of(scope, placed), at);
}

placement_pose place(const fp::FpScope& scope, const version& snapshot, const placement& placed, tile_origin origin,
                     product_outcome& outcome) {
    const auto& [archetype, object] = placed;
    const auto at = anchor(scope, product_view_of(snapshot, product_need::world), placed, outcome);
    if (outcome.failed())
        return {};
    const auto yaw = yaw_of(scope, placed);
    const auto turn = planar_basis(scope, placed);
    return {rotated_dimensions(archetype, object.rotation),
            yaw,
            turn,
            at,
            local_anchor(scope, placed, origin),
            rotate_then_translate(scope, yaw, at),
            orientation(scope, yaw, is_cardinal(turn))};
}

attached_object find_attached(const product_view& view, region_coord region, std::uint32_t slot,
                              product_outcome& outcome) {
    const auto* body = view.resident(region);
    const auto* object = body ? object_at(*body, slot, outcome) : nullptr;
    return {object, object ? find_archetype(*view.catalog, object->archetype_id) : nullptr};
}

object_placement resolved_placement(const fp::FpScope& scope, const product_view& view, const placement& placed,
                                    tile_origin origin, product_outcome& outcome) {
    const auto at = anchor(scope, view, placed, outcome);
    if (outcome.failed())
        return {};
    const auto& [archetype, object] = placed;
    const auto size = rotated_dimensions(archetype, object.rotation);
    const auto local = local_anchor(scope, placed, origin);
    return {true, archetype.is_roof, size.x, size.z, local.x, local.z, at.y, yaw_of(scope, placed)};
}

object_placement place_object(const fp::FpScope& scope, const version& snapshot, std::u16string_view archetype_key,
                              tile_coord anchor_tile, std::int32_t rotation, tile_origin origin) {
    const auto view = product_view_of(snapshot, product_need::catalog);
    const auto* archetype = find_archetype(*view.catalog, manifest_text(std::u16string(archetype_key)));
    if (!archetype)
        return {};
    region_object object;
    object.x = anchor_tile.x;
    object.z = anchor_tile.z;
    object.plane = anchor_tile.plane;
    object.rotation = rotation;
    product_outcome outcome;
    const auto placed = resolved_placement(scope, view, {*archetype, object}, origin, outcome);
    if (outcome.failed())
        throw std::out_of_range("A corner under the anchor cannot be read");
    return placed;
}

} // namespace khaoz::worlddata::tiles
