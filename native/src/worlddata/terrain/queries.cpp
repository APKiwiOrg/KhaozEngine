#include "queries.hpp"

#include "noise.hpp"
#include "worlddata/math/portable_math.hpp"

namespace khaoz::worlddata::terrain {

namespace {

vec3 ray_position(const ray_desc& ray, float distance) noexcept {
    return {ray.origin.x + ray.direction.x * distance, ray.origin.y + ray.direction.y * distance,
            ray.origin.z + ray.direction.z * distance};
}

} // namespace

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Matches the terrain ground ABI operands.
ground_sample sample_ground(const fp::FpScope& scope, const version& snapshot, float x, float z,
                            float max_slope_radians, uint32_t channels) {
    ground_sample result{};
    if ((channels & ground_height_channel) != 0u)
        result.height = sample_height(scope, snapshot, x, z);
    if ((channels & (ground_normal_channel | ground_walkable_channel)) != 0u) {
        const auto normal = sample_normal(scope, snapshot, x, z);
        if ((channels & ground_normal_channel) != 0u)
            result.normal = normal;
        if ((channels & ground_walkable_channel) != 0u)
            result.walkable = math::acosf(clamp_unit(normal.y)) <= max_slope_radians;
    }
    return result;
}

float advance_ray_distance(float distance, const ray_desc& ray) noexcept {
    const float next = distance + ray.step;
    // A step below the local float resolution cannot advance the march.
    return next <= distance ? ray.max_distance : next;
}

ray_hit raycast(const fp::FpScope& scope, const version& snapshot, const ray_desc& ray) {
    if (ray.origin.y - sample_height(scope, snapshot, ray.origin.x, ray.origin.z) <= 0.0f)
        return {ray.origin, 1, {}};

    float previous = 0.0f;
    float distance = ray.step;
    while (previous < ray.max_distance) {
        if (distance > ray.max_distance)
            distance = ray.max_distance;

        const auto position = ray_position(ray, distance);
        if (position.y - sample_height(scope, snapshot, position.x, position.z) <= 0.0f) {
            float lo = previous;
            float hi = distance;
            for (int32_t i = 0; i < ray.bisect_iterations; ++i) {
                const float mid = 0.5f * (lo + hi);
                const auto midpoint = ray_position(ray, mid);
                if (midpoint.y - sample_height(scope, snapshot, midpoint.x, midpoint.z) <= 0.0f)
                    hi = mid;
                else
                    lo = mid;
            }
            auto result = ray_position(ray, hi);
            result.y = sample_height(scope, snapshot, result.x, result.z);
            return {result, 1, {}};
        }

        previous = distance;
        distance = advance_ray_distance(distance, ray);
    }
    return {};
}

} // namespace khaoz::worlddata::terrain
