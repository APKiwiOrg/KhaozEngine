#include "point_shadow_casters.hpp"

#include "shadow_caster_math.hpp"

#include <algorithm>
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

// Sixteen steps let a dissolve move without redrawing every static row it touches on each frame.
uint64_t caster_word(const rigid_shadow_source& source) noexcept {
    const float steps = source.dissolve > 0.0F ? std::min(source.dissolve, 1.0F) * 16.0F : 0.0F;
    auto word = static_cast<uint32_t>(steps - std::remainder(steps, 1.0F));
    if (source.complement)
        word |= 1U << 8U;
    if (source.cut)
        word |= 1U << 9U;
    return word | (uint64_t{static_cast<uint8_t>(source.kind)} << 32U);
}

} // namespace

void point_shadow_casters::collect(const packed_rigid_instances& rigid, std::span<const casting_patch> plants,
                                   const asset_store& assets, const recording_meshes& meshes,
                                   const point_caster_rules& rules) {
    interior_version_ = rules.interior_version;
    signatures_.begin(casters_, index_);
    moving_index_.reset();
    for (std::size_t index = 0; const auto& run : rigid.runs) {
        const auto number = index++;
        const auto* mesh = meshes[number];
        if (!mesh || !mesh->casts_shadows(rules.terrain_casts))
            continue;
        for (uint32_t slot = run.start; slot < run.start + run.count; ++slot) {
            const auto& source = rigid.shadow_sources[slot];
            if (source.casts()) {
                casters_.push_back({number, run.mesh_key, slot, source});
                const auto sphere = shadow_world_sphere(source, mesh->shadow_bounds, rules.fused_transforms);
                index_.add(sphere);
                if (source.moving)
                    moving_index_.add(sphere);
            }
        }
    }
    foliage_.collect(plants, assets, rules.fused_transforms, index_);
    signatures_.compare(casters_, index_, foliage_);
}

point_shadow_casters::touched point_shadow_casters::query(const point_shadow_shape& shape) {
    const auto found = index_.query(shape);
    const auto plants = std::ranges::lower_bound(found, casters_.size());
    const auto rigid = static_cast<std::size_t>(plants - found.begin());
    return {found.first(rigid), found.subspan(rigid)};
}

void point_shadow_casters::classify(point_shadow_request& request) {
    const auto& shape = request.absolute;
    if (const auto previous = signatures_.reuse(request, interior_version_)) {
        request.signature = *previous;
        request.touches_moving = moving_index_.size() != 0 && !moving_index_.query(shape).empty();
        return;
    }
    request.touches_moving = false;
    auto signature = signature_seed;
    mix(signature, interior_version_);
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
    const auto [rigid, plants] = query(shape);
    for (const auto index : rigid) {
        const auto& caster = casters_[index];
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
        mix(run_hash, caster_word(caster.source));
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
    for (const auto number : plants) {
        const auto& plant = foliage_.at(number);
        mix(signature, plant.mesh);
        if (plant.anchor != nullptr)
            for (const auto axis : *plant.anchor)
                mix(signature, static_cast<uint64_t>(axis));
        mix_matrix(signature, plant.transform);
    }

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
    signatures_.remember(request, interior_version_);
}

std::span<const uint32_t> point_shadow_casters::append_spans(const point_shadow_shape& shape, point_caster_layer layer,
                                                             std::vector<point_caster_span>& output) {
    const auto first = output.size();
    uint64_t previous_key = 0;
    const auto [rigid, plants] = query(shape);
    for (const auto index : rigid) {
        const auto& caster = casters_[index];
        if (layer != point_caster_layer::all && (layer == point_caster_layer::moving) != caster.source.moving)
            continue;
        if (output.size() > first && previous_key == caster.mesh_key && output.back().kind == caster.source.kind &&
            output.back().first + output.back().count == caster.slot)
            ++output.back().count;
        else
            output.push_back({caster.run, caster.slot, 1, caster.source.kind});
        previous_key = caster.mesh_key;
    }
    return layer == point_caster_layer::moving ? std::span<const uint32_t>{} : plants;
}

} // namespace khaoz::render
