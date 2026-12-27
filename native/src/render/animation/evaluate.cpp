#include "evaluate.hpp"

#include <algorithm>

namespace khaoz::render::animation {
namespace {

// The keys of one channel around time: the clamped ends, or a segment and how far into it.
struct key_position {
    uint32_t left{};
    uint32_t right{};
    float fraction{};
};

key_position locate(std::span<const float> times, float time, bool step) noexcept {
    const auto count = static_cast<uint32_t>(times.size());
    if (count == 1 || time <= times[0])
        return {0, 0, 0.0F};
    if (time >= times[count - 1])
        return {count - 1, count - 1, 0.0F};
    // A linear scan like KeyframeMath, so unsorted times land on the same segment.
    uint32_t left = 0;
    while (left + 2 < count && times[left + 1] <= time)
        ++left;
    if (step)
        return {left, left, 0.0F};
    const float span = times[left + 1] - times[left];
    return {left, left + 1, span > 1e-9F ? (time - times[left]) / span : 0.0F};
}

frame_vec3 sample_vector(const clip_data& clip, const khaoz_animation_channel& channel, float time,
                         bool fused) noexcept {
    if (channel.count == 0)
        return {};
    const auto at = locate({clip.times.data() + channel.first_time, channel.count}, time, channel.step != 0);
    const frame_vec3& left = clip.vectors[channel.first_value + at.left];
    if (at.left == at.right)
        return left;
    return lerp(left, clip.vectors[channel.first_value + at.right], at.fraction, fused);
}

quaternion sample_rotation(const clip_data& clip, const khaoz_animation_channel& channel, float time) noexcept {
    if (channel.count == 0)
        return {0.0F, 0.0F, 0.0F, 1.0F};
    const auto at = locate({clip.times.data() + channel.first_time, channel.count}, time, channel.step != 0);
    const quaternion& left = clip.quaternions[channel.first_value + at.left];
    if (at.left == at.right)
        return left;
    return normalize(slerp(left, clip.quaternions[channel.first_value + at.right], at.fraction));
}

} // namespace

void sample(const skeleton_data& skeleton, const clip_data& clip, float time, bool fused,
            std::span<pose> out) noexcept {
    std::ranges::copy(skeleton.rest, out.begin());
    for (const khaoz_animation_track& track : clip.tracks) {
        if (track.node < 0)
            continue;
        const auto node = static_cast<size_t>(track.node);
        const pose& rest = skeleton.rest[node];
        pose result = rest;
        if ((track.channels & KHAOZ_ANIMATION_CHANNEL_TRANSLATION) != 0)
            result.translation = sample_vector(clip, track.translation, time, fused);
        if ((track.channels & KHAOZ_ANIMATION_CHANNEL_ROTATION) != 0)
            result.rotation = sample_rotation(clip, track.rotation, time);
        if ((track.channels & KHAOZ_ANIMATION_CHANNEL_SCALE) != 0)
            result.scale = sample_vector(clip, track.scale, time, fused);
        out[node] = result;
    }
}

void composite(const layer_input& layer, bool fused, std::span<pose> composited) noexcept {
    const bool additive = !layer.reference.empty();
    for (size_t node = 0; node < composited.size(); ++node) {
        const float weight = layer.mask == nullptr ? layer.weight : layer.weight * layer.mask->weights[node];
        if (weight <= 0.0F)
            continue;
        if (additive)
            composited[node] = add(composited[node], layer.sampled[node], layer.reference[node], weight);
        else if (weight >= 1.0F)
            composited[node] = layer.sampled[node];
        else
            composited[node] = blend(composited[node], layer.sampled[node], weight, fused);
    }
}

void compose(const skeleton_data& skeleton, std::span<const pose> locals, bool fused, std::span<matrix> world,
             std::span<matrix> joints) noexcept {
    for (size_t node = 0; node < locals.size(); ++node) {
        const matrix local = to_matrix(locals[node], fused);
        const int32_t parent = skeleton.parents[node];
        if (parent < 0) {
            world[node] = local;
            continue;
        }
        const matrix& above = world[static_cast<size_t>(parent)];
        world[node] = fused ? product<true>(local, above) : product<false>(local, above);
    }
    for (size_t joint = 0; joint < joints.size(); ++joint)
        joints[joint] = world[static_cast<size_t>(skeleton.joints[joint])];
}

} // namespace khaoz::render::animation
