#include "frame_packers.hpp"

#include "frame_math.hpp"

#include <algorithm>
#include <bit>
#include <cstring>

namespace khaoz::render {

namespace {

constexpr auto stride = sizeof(khaoz_render_rigid_instance);
constexpr auto empty_bucket = UINT32_MAX;

khaoz_render_rigid_instance read_instance(std::span<const std::byte> records, std::size_t index) noexcept {
    khaoz_render_rigid_instance instance{};
    std::memcpy(&instance, records.subspan(index * stride, stride).data(), stride);
    return instance;
}

rigid_image pack_instance(const khaoz_render_rigid_instance& source, const khaoz_render_frame_view& view, float cutoff,
                          bool reduce_absolute) noexcept {
    rigid_image image{};
    std::ranges::copy(source.transform, image.model.begin());
    if ((source.flags & KHAOZ_RENDER_RIGID_ANCHORED) != 0) {
        image.model[12] = anchor_relative(source.anchor_x, view.render_origin[0], source.transform[12]);
        image.model[13] = anchor_relative(source.anchor_y, view.render_origin[1], source.transform[13]);
        image.model[14] = anchor_relative(source.anchor_z, view.render_origin[2], source.transform[14]);
    } else if (reduce_absolute) {
        for (std::size_t axis = 0; axis < 3; ++axis)
            image.model[12 + axis] -= view.render_origin[axis];
    }
    std::ranges::copy(source.tint, image.tint.begin());
    const bool dissolving = source.dissolve > 0.0F || source.dissolve_complement > 0.0F;
    if (dissolving) {
        std::ranges::copy(source.dissolve_edge_color, image.emissive.begin());
        image.dissolve = source.dissolve;
        image.dissolve_edge_width = source.dissolve_edge_width;
        image.dissolve_complement = source.dissolve_complement;
    } else {
        std::ranges::copy(source.emissive, image.emissive.begin());
    }
    image.spec_params = {source.specular, source.shininess, cutoff > 0.0F ? cutoff : 0.0F,
                         static_cast<float>((source.flags & KHAOZ_RENDER_RIGID_CUT_INSIDE_INTERIORS) != 0)};
    return image;
}

std::size_t mesh_bucket(uint64_t mesh, std::size_t mask) noexcept {
    mesh ^= mesh >> 33U;
    mesh *= UINT64_C(0xff51afd7ed558ccd);
    mesh ^= mesh >> 33U;
    return static_cast<std::size_t>(mesh) & mask;
}

} // namespace

void packed_rigid_instances::reserve(uint32_t count) {
    runs.reserve(count);
    images.reserve(count);
    main_pass.reserve(count);
    buckets_.reserve(std::bit_ceil(std::size_t{count} * 2));
    slots_.reserve(count);
    cursors_.reserve(count);
}

void packed_rigid_instances::pack(std::span<const std::byte> records, const khaoz_render_frame_view& view,
                                  mesh_material_lookup lookup, bool collect_shadows, bool collect_motion) {
    const auto count = records.size() / stride;
    runs.clear();
    culled_count = 0;
    shadow_only_count = 0;
    slots_.resize(count);
    buckets_.resize(std::bit_ceil(count * 2));
    std::ranges::fill(buckets_, empty_bucket);
    const auto mask = buckets_.size() - 1;
    bool reduce_absolute = std::ranges::any_of(view.render_origin, [](float axis) { return axis != 0.0F; });
    for (std::size_t i = 0; i < count; ++i) {
        auto source = read_instance(records, i);
        auto bucket = mesh_bucket(source.mesh_key, mask);
        while (buckets_[bucket] != empty_bucket && runs[buckets_[bucket]].mesh_key != source.mesh_key)
            bucket = (bucket + 1) & mask;
        auto& slot = buckets_[bucket];
        if (slot == empty_bucket) {
            slot = static_cast<uint32_t>(runs.size());
            runs.push_back({.mesh_key = source.mesh_key});
        }
        if ((source.flags & KHAOZ_RENDER_RIGID_EARLY_CULLED) == 0) {
            ++runs[slot].count;
            if ((source.flags & KHAOZ_RENDER_RIGID_CUT_INSIDE_INTERIORS) != 0)
                ++runs[slot].cut_count;
            reduce_absolute |= (source.flags & KHAOZ_RENDER_RIGID_ANCHORED) != 0;
        } else {
            ++culled_count;
        }
        slots_[i] = slot;
    }

    materials.resize(runs.size());
    cursors_.resize(runs.size());
    uint32_t start = 0;
    for (std::size_t slot = 0; slot < runs.size(); ++slot) {
        auto& run = runs[slot];
        materials[slot] = lookup(run.mesh_key);
        run.start = start;
        cursors_[slot] = {start, start + run.cut_count};
        start += run.count;
    }

    images.resize(start);
    main_pass.resize(start);
    motion_keys.resize(collect_motion ? start : 0);
    shadow_sources.resize(collect_shadows ? start : 0);
    for (std::size_t i = 0; i < count; ++i) {
        auto source = read_instance(records, i);
        if ((source.flags & KHAOZ_RENDER_RIGID_EARLY_CULLED) != 0)
            continue;
        const std::size_t partition = (source.flags & KHAOZ_RENDER_RIGID_CUT_INSIDE_INTERIORS) != 0 ? 0 : 1;
        const auto slot = cursors_[slots_[i]][partition]++;
        images[slot] = pack_instance(source, view, materials[slots_[i]].alpha_cutoff, reduce_absolute);
        if (collect_motion)
            motion_keys[slot] = source.motion_key;
        if (collect_shadows) {
            auto& shadow = shadow_sources[slot];
            std::ranges::copy(source.transform, shadow.transform.begin());
            shadow.anchor = {source.anchor_x, source.anchor_y, source.anchor_z};
            shadow.anchored = (source.flags & KHAOZ_RENDER_RIGID_ANCHORED) != 0;
            shadow.casts = (source.flags & KHAOZ_RENDER_RIGID_CASTS_SHADOWS) != 0;
            shadow.moving = (source.flags & KHAOZ_RENDER_RIGID_DYNAMIC_SHADOW) != 0;
        }
        const bool shadow_only = (source.flags & KHAOZ_RENDER_RIGID_SHADOW_ONLY) != 0;
        const bool culled = (source.flags & KHAOZ_RENDER_RIGID_MAIN_PASS_CULLED) != 0;
        shadow_only_count += static_cast<uint32_t>(shadow_only);
        culled_count += static_cast<uint32_t>(!shadow_only && culled);
        main_pass[slot] = static_cast<uint8_t>(!shadow_only && !culled);
    }
}

} // namespace khaoz::render
