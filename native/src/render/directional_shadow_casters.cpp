#include "directional_shadow_casters.hpp"

#include <algorithm>

namespace khaoz::render {
namespace {

mesh_shadow_bounds world_sphere(const rigid_shadow_source& source, mesh_shadow_bounds local, bool fused_transforms) {
    auto world = source.transform;
    if (source.anchored)
        for (std::size_t axis = 0; axis < source.anchor.size(); ++axis)
            world[12 + axis] = static_cast<float>(static_cast<double>(source.anchor[axis]) + world[12 + axis]);
    const float x = cascade_length({world[0], world[1], world[2]});
    const float y = cascade_length({world[4], world[5], world[6]});
    const float z = cascade_length({world[8], world[9], world[10]});
    return {cascade_transform(local.center, world, fused_transforms), local.radius * std::max(x, std::max(y, z))};
}

bool within_capture(mesh_shadow_bounds sphere, const khaoz_render_shadow_capture& capture) {
    for (uint32_t i = 0; i < capture.count; ++i) {
        const auto index = i * 3;
        bool intersects = true;
        for (std::size_t axis = 0; axis < 3; ++axis) {
            intersects &= capture.caster_mins[index + axis] <= sphere.center[axis] + sphere.radius &&
                          capture.caster_maxes[index + axis] >= sphere.center[axis] - sphere.radius;
        }
        if (intersects)
            return true;
    }
    return capture.count == 0;
}

void split_spans(std::span<const directional_caster_span> spans, std::span<const uint8_t> masks,
                 const khaoz_render_shadow_settings& settings, uint32_t cascade,
                 std::vector<directional_caster_span>& result) {
    result.clear();
    std::size_t candidate = 0;
    const auto bit = 1U << cascade;
    const auto merge_gap = static_cast<uint32_t>(std::max(0, settings.cull_merge_gap));
    for (const auto& span : spans) {
        directional_caster_span kept{span.key, 0, 0};
        uint32_t gap = 0;
        for (uint32_t i = 0; i < span.count; ++i) {
            if ((masks[candidate++] & bit) != 0) {
                if (kept.count == 0)
                    kept.first = span.first + i;
                kept.count += gap + 1;
                gap = 0;
            } else if (kept.count != 0 && ++gap > merge_gap) {
                result.push_back(kept);
                kept.count = 0;
                gap = 0;
            }
        }
        if (kept.count != 0)
            result.push_back(kept);
    }
}

} // namespace

void directional_shadow_casters::collect(const packed_rigid_instances& rigid, const asset_store& assets,
                                         bool fused_transforms) {
    current_.clear();
    full_spans_.clear();
    for (const auto& run : rigid.runs) {
        if (run.count == 0)
            continue;
        const auto mesh = assets.mesh_for_packet(run.mesh_key);
        if (!mesh)
            continue;
        directional_caster_span span{run.mesh_key, run.start, 0};
        for (uint32_t i = run.start; i < run.start + run.count; ++i) {
            const auto& source = rigid.shadow_sources[i];
            if (source.casts) {
                if (span.count == 0)
                    span.first = i;
                ++span.count;
                current_.push_back({run.mesh_key, source, world_sphere(source, mesh->shadow_bounds, fused_transforms)});
            } else if (span.count != 0) {
                full_spans_.push_back(span);
                span.count = 0;
            }
        }
        if (span.count != 0)
            full_spans_.push_back(span);
    }
}

void directional_shadow_casters::cull(const cascade_fits& fits, const khaoz_render_shadow_settings& settings,
                                      const khaoz_render_shadow_capture& capture, cascade_vec origin) {
    if (settings.cascade_culling == 0 && capture.count == 0) {
        for (uint32_t i = 0; i < fits.count; ++i)
            cascades_[i] = full_spans_;
        return;
    }

    std::array<cascade_cull, KHAOZ_RENDER_MAX_CASCADES> visibility;
    for (uint32_t i = 0; i < fits.count; ++i)
        visibility[i] = cascade_cull{fits.matrices[i], settings.resolution};
    masks_.resize(current_.size());
    for (std::size_t i = 0; i < current_.size(); ++i) {
        const auto sphere = current_[i].bounds;
        uint8_t mask = 0;
        if (within_capture(sphere, capture)) {
            const auto center = sphere.center - origin;
            for (uint32_t cascade = 0; cascade < fits.count; ++cascade)
                if (visibility[cascade].intersects(center, sphere.radius))
                    mask |= static_cast<uint8_t>(1U << cascade);
        }
        masks_[i] = mask;
    }

    for (uint32_t i = 0; i < fits.count; ++i)
        split_spans(full_spans_, masks_, settings, i, cascades_[i]);
}

} // namespace khaoz::render
