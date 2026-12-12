#include "point_shadow_casters.hpp"

#include "shadow_caster_math.hpp"

#include <bit>
#include <cmath>
#include <cstddef>
#include <limits>

namespace khaoz::render {
namespace {

constexpr uint64_t signature_seed = UINT64_C(0x27D4EB2F165667C5);
constexpr uint64_t signature_prime_a = UINT64_C(0x9E3779B185EBCA87);
constexpr uint64_t signature_prime_b = UINT64_C(0xC2B2AE3D27D4EB4F);

void mix(uint64_t& hash, uint64_t word) noexcept {
    hash += word * signature_prime_b;
    hash = std::rotl(hash, 31) * signature_prime_a;
}

void mix_matrix(uint64_t& hash, std::span<const float, 16> matrix) noexcept {
    for (std::size_t i = 0; i < matrix.size(); i += 2) {
        const auto low = std::bit_cast<uint32_t>(matrix[i]);
        const auto high = std::bit_cast<uint32_t>(matrix[i + 1]);
        mix(hash, low | (uint64_t{high} << 32U));
    }
}

void mix_translation(uint64_t& hash, frame_vec3 position) noexcept {
    const std::array<float, 16> matrix{1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, position[0], position[1], position[2], 1};
    mix_matrix(hash, matrix);
}

uint64_t quantized(float metres) noexcept {
    const float scaled = metres * 1000.0F;
    if (std::isnan(scaled))
        return 0;
    constexpr auto lowest = std::numeric_limits<int64_t>::min();
    constexpr auto highest = std::numeric_limits<int64_t>::max();
    if (scaled <= static_cast<float>(lowest))
        return static_cast<uint64_t>(lowest);
    if (scaled >= static_cast<float>(highest))
        return static_cast<uint64_t>(highest);
    return static_cast<uint64_t>(static_cast<int64_t>(scaled - std::remainder(scaled, 1.0F)));
}

bool touches(mesh_shadow_bounds sphere, const point_shadow_shape& shape) noexcept {
    const auto from_light = sphere.center - shape.center;
    const float distance_squared = dot(from_light, from_light);
    const float reach = sphere.radius + shape.radius;
    if (distance_squared > reach * reach)
        return false;
    if (shape.near_radius > 0.0F && std::sqrt(distance_squared) + sphere.radius <= shape.near_radius)
        return false;
    if (!shape.exclusion.has_volume())
        return true;
    for (std::size_t axis = 0; axis < sphere.center.size(); ++axis)
        if (!(sphere.center[axis] - sphere.radius >= shape.exclusion.minimum[axis] &&
              sphere.center[axis] + sphere.radius <= shape.exclusion.maximum[axis]))
            return true;
    return false;
}

} // namespace

void point_shadow_casters::collect(const packed_rigid_instances& rigid, const asset_store& assets, bool fused) {
    casters_.clear();
    for (const auto& run : rigid.runs) {
        const auto mesh = assets.mesh_for_packet(run.mesh_key);
        if (!mesh)
            continue;
        for (uint32_t slot = run.start; slot < run.start + run.count; ++slot) {
            const auto& source = rigid.shadow_sources[slot];
            if (source.casts)
                casters_.push_back(
                    {*mesh, run.mesh_key, slot, shadow_world_sphere(source, mesh->shadow_bounds, fused), source});
        }
    }
}

void point_shadow_casters::classify(point_shadow_request& request) const noexcept {
    auto signature = signature_seed;
    const auto& shape = request.absolute;
    mix(signature, 0);
    for (float value : shape.center)
        mix(signature, quantized(value));
    mix(signature, quantized(shape.radius));
    mix(signature, quantized(shape.near_radius));
    for (float value : shape.exclusion.minimum)
        mix(signature, quantized(value));
    for (float value : shape.exclusion.maximum)
        mix(signature, quantized(value));

    uint64_t combined = 0;
    uint64_t run_hash = signature_seed;
    uint64_t count = 0;
    uint64_t previous_key = 0;
    for (const auto& caster : casters_) {
        if (!touches(caster.bounds, shape))
            continue;
        if (caster.source.moving) {
            request.touches_moving = true;
            continue;
        }
        if (count != 0 && previous_key != caster.mesh_key) {
            combined += run_hash;
            run_hash = signature_seed;
        }
        previous_key = caster.mesh_key;
        ++count;
        mix(run_hash, caster.mesh_key);
        mix(run_hash, UINT64_C(1) << 32U);
        mix_matrix(run_hash, absolute_shadow_transform(caster.source));
        if (caster.source.anchored) {
            for (const auto anchor : caster.source.anchor)
                mix(run_hash, static_cast<uint64_t>(anchor));
            mix_matrix(run_hash, caster.source.transform);
        }
    }
    if (count != 0)
        combined += run_hash;
    mix(signature, combined);
    mix(signature, count);

    const auto& light = request.source->light;
    if ((light.flags & KHAOZ_RENDER_POINT_LIGHT_ANCHORED) != 0) {
        for (const auto anchor : {light.anchor_x, light.anchor_y, light.anchor_z})
            mix(signature, static_cast<uint64_t>(anchor));
        mix_translation(signature, xyz(std::span{light.position_radius}.first<3>()));
        const point_shadow_box local{xyz(light.exclusion_min), xyz(light.exclusion_max)};
        if (local.has_volume()) {
            mix_translation(signature, local.minimum);
            mix_translation(signature, local.maximum);
        }
    }
    request.signature = signature;
}

void point_shadow_casters::append_spans(const point_shadow_shape& shape, point_caster_layer layer,
                                        std::vector<point_caster_span>& output) const {
    const auto first = output.size();
    uint64_t previous_key = 0;
    for (const auto& caster : casters_) {
        if ((layer != point_caster_layer::all && (layer == point_caster_layer::moving) != caster.source.moving) ||
            !touches(caster.bounds, shape))
            continue;
        if (output.size() > first && previous_key == caster.mesh_key &&
            output.back().first + output.back().count == caster.slot)
            ++output.back().count;
        else
            output.push_back({caster.mesh, caster.slot, 1});
        previous_key = caster.mesh_key;
    }
}

} // namespace khaoz::render
