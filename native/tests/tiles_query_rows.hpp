#pragma once

#include "tiles_manifest_frame.hpp"
#include "tiles_trace_rows.hpp"
#include "worlddata/tiles/ground_lattice.hpp"
#include "worlddata/tiles/ground_ray.hpp"

#include <cmath>
#include <cstdint>
#include <limits>
#include <optional>

namespace khaoz::worlddata::tiles::trace {

inline height_request read_height_request(row_reader& input) {
    const auto x = single(input), z = single(input);
    return {x, z, integer(input)};
}

inline ray_request read_ray_request(row_reader& input) {
    const auto vector = [&] {
        const auto x = single(input), y = single(input);
        return vec3{x, y, single(input)};
    };
    const auto origin = vector(), direction = vector();
    const auto max_metres = single(input);
    return {integer(input), origin, direction, max_metres};
}

/// The bits of a computed NaN differ between processors, so its row has one fixed form.
inline std::optional<float> portable(float value) {
    return std::isnan(value) ? std::numeric_limits<float>::quiet_NaN() : value;
}

/// A miss has a height of zero.
inline void add_height(manifest_frame& rows, const height_result& height) {
    rows.present_row(1, height.found);
    rows.number(2, field_type::f32, portable(height.metres));
}

/// Only the first field is present after a miss.
inline void add_hit(manifest_frame& rows, const ray_hit& hit) {
    rows.present_row(1, hit.found);
    const auto add = [&](std::uint32_t id, field_type type, auto value) {
        rows.number(id, type, hit.found ? std::optional(value) : std::nullopt);
    };
    add(2, field_type::i32, hit.tile.x);
    add(3, field_type::i32, hit.tile.z);
    add(4, field_type::i32, hit.tile.plane);
    add(5, field_type::f32, hit.point.x);
    add(6, field_type::f32, hit.point.y);
    add(7, field_type::f32, hit.point.z);
    add(8, field_type::f32, hit.distance_metres);
}

} // namespace khaoz::worlddata::tiles::trace
