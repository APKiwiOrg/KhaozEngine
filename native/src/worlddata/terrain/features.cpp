#include "features.hpp"

#include "worlddata/math/portable_math.hpp"

#include <algorithm>
#include <cmath>

namespace khaoz::worlddata::terrain {

namespace {

point relative(point position, point origin) noexcept { return {position.x - origin.x, position.z - origin.z}; }
float dot(point left, point right) noexcept { return left.x * right.x + left.z * right.z; }
float length(point value) noexcept { return std::sqrt(dot(value, value)); }

struct line_projection {
    float along;
    float perpendicular() const noexcept {
        return length({offset.x - direction.x * along, offset.z - direction.z * along});
    }

    point offset;
    point direction;
};

line_projection project(point offset, point direction) noexcept { return {dot(offset, direction), offset, direction}; }

float apply_lake(const fp::FpScope& scope, const lake& value, point position, float height) noexcept {
    const float distance = length(relative(position, {value.center_x, value.center_z}));
    const float carve =
        1.0f - smooth_step(scope, value.radius * value.inner_fraction, value.radius * value.outer_fraction, distance);
    return height - value.depth * carve;
}

float apply_ridge(const fp::FpScope& scope, const ridge& value, point position, float height) noexcept {
    const auto projection =
        project(relative(position, {value.point_x, value.point_z}), {value.direction_x, value.direction_z});
    const float perpendicular = projection.perpendicular();
    const float wall = value.height * math::expf(-(perpendicular * perpendicular) / (2.0f * value.width * value.width));
    const float gate = value.pass_width > 0.0f ? smooth_step(scope, value.pass_width * 0.5f, value.pass_width,
                                                             std::abs(projection.along - value.pass_along))
                                               : 1.0f;
    return height + wall * gate;
}

float apply_flatten(const fp::FpScope& scope, const flatten& value, point position, float height) noexcept {
    const float distance = length(relative(position, {value.center_x, value.center_z}));
    const float t = 1.0f - smooth_step(scope, value.radius * (1.0f - value.blend), value.radius, distance);
    return height + (value.target_height - height) * t;
}

float pass_gate(const fp::FpScope& scope, point offset, std::span<const rim_pass> passes) noexcept {
    float gate = 1.0f;
    for (const auto& pass : passes) {
        const auto projection = project(offset, {math::cosf(pass.angle_radians), math::sinf(pass.angle_radians)});
        if (projection.along <= 0.0f)
            continue;
        const float half_width = max_dotnet(0.0f, pass.half_width);
        const float falloff = max_dotnet(0.001f, pass.falloff);
        const float opening = smooth_step(scope, half_width, half_width + falloff, projection.perpendicular());
        if (opening < gate)
            gate = opening;
    }
    return gate;
}

float apply_rim(const fp::FpScope& scope, const rim& value, std::span<const rim_pass> passes, point position,
                float height) noexcept {
    const auto offset = relative(position, {value.center_x, value.center_z});
    const float t = smooth_step(scope, value.inner_radius, value.outer_radius, length(offset));
    if (t <= 0.0f)
        return height;

    float crest = 1.0f;
    if (value.ruggedness > 0.0f) {
        const point scaled{position.x * value.crest_frequency, position.z * value.crest_frequency};
        crest = 1.0f + value.ruggedness * octave_noise(scope, scaled, value.seed, {}, noise_kind::signed_value);
    }
    const float gate = pass_gate(scope, offset, passes.subspan(value.pass_offset, value.pass_count));
    return height + value.wall_height * t * crest * gate;
}

} // namespace

bool valid_feature(const feature& value, std::size_t pass_count) noexcept {
    switch (value.kind) {
    case KHAOZ_TERRAIN_LAKE:
    case KHAOZ_TERRAIN_RIDGE:
    case KHAOZ_TERRAIN_FLATTEN:
        return true;
    case KHAOZ_TERRAIN_RIM: {
        const auto& wall = value.data.rim;
        return wall.pass_offset <= pass_count && wall.pass_count <= pass_count - wall.pass_offset;
    }
    default:
        return false;
    }
}

feature prepare_feature(const fp::FpScope&, feature value) noexcept {
    if (value.kind == KHAOZ_TERRAIN_RIDGE) {
        auto& wall = value.data.ridge;
        const point direction{wall.direction_x, wall.direction_z};
        if (dot(direction, direction) > 1e-12f) {
            const float magnitude = length(direction);
            wall.direction_x /= magnitude;
            wall.direction_z /= magnitude;
        } else {
            wall.direction_x = 1.0f;
            wall.direction_z = 0.0f;
        }
        wall.width = max_dotnet(0.001f, wall.width);
        wall.pass_width = wall.pass_width > 0.0f ? max_dotnet(0.001f, wall.pass_width) : 0.0f;
    } else if (value.kind == KHAOZ_TERRAIN_RIM) {
        auto& wall = value.data.rim;
        wall.outer_radius = max_dotnet(wall.inner_radius + 0.001f, wall.outer_radius);
        wall.ruggedness = std::clamp(wall.ruggedness, 0.0f, 1.0f);
    }
    return value;
}

float apply_feature(const fp::FpScope& scope, const feature& prepared, std::span<const rim_pass> passes, point position,
                    float height) noexcept {
    switch (prepared.kind) {
    case KHAOZ_TERRAIN_LAKE:
        return apply_lake(scope, prepared.data.lake, position, height);
    case KHAOZ_TERRAIN_RIDGE:
        return apply_ridge(scope, prepared.data.ridge, position, height);
    case KHAOZ_TERRAIN_FLATTEN:
        return apply_flatten(scope, prepared.data.flatten, position, height);
    case KHAOZ_TERRAIN_RIM:
        return apply_rim(scope, prepared.data.rim, passes, position, height);
    default:
        return height;
    }
}

} // namespace khaoz::worlddata::terrain
