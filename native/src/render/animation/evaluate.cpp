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

template <form Form>
frame_vec3 sample_vector(const clip_data& clip, const khaoz_animation_channel& channel, float time) noexcept {
    if (channel.count == 0)
        return {};
    const auto at = locate({clip.times.data() + channel.first_time, channel.count}, time, channel.step != 0);
    const frame_vec3& left = clip.vectors[channel.first_value + at.left];
    if (at.left == at.right)
        return left;
    return lerp<Form>(left, clip.vectors[channel.first_value + at.right], at.fraction);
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

template <form Form>
void sample_as(const skeleton_data& skeleton, const clip_data& clip, float time, std::span<pose> out) noexcept {
    std::ranges::copy(skeleton.rest, out.begin());
    for (const khaoz_animation_track& track : clip.tracks) {
        if (track.node < 0)
            continue;
        const auto node = static_cast<size_t>(track.node);
        const pose& rest = skeleton.rest[node];
        pose result = rest;
        if ((track.channels & KHAOZ_ANIMATION_CHANNEL_TRANSLATION) != 0)
            result.translation = sample_vector<Form>(clip, track.translation, time);
        if ((track.channels & KHAOZ_ANIMATION_CHANNEL_ROTATION) != 0)
            result.rotation = sample_rotation(clip, track.rotation, time);
        if ((track.channels & KHAOZ_ANIMATION_CHANNEL_SCALE) != 0)
            result.scale = sample_vector<Form>(clip, track.scale, time);
        out[node] = result;
    }
}

template <form Form> void composite_as(const layer_input& layer, std::span<pose> composited) noexcept {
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
            composited[node] = blend<Form>(composited[node], layer.sampled[node], weight);
    }
}

template <form Form>
void compose_as(const skeleton_data& skeleton, std::span<const pose> locals, std::span<matrix> world,
                std::span<matrix> joints) noexcept {
    for (size_t node = 0; node < locals.size(); ++node) {
        const matrix local = to_matrix(locals[node], Form != form::two_step);
        const int32_t parent = skeleton.parents[node];
        if (parent < 0) {
            world[node] = local;
            continue;
        }
        world[node] = product<Form>(local, world[static_cast<size_t>(parent)]);
    }
    for (size_t joint = 0; joint < joints.size(); ++joint)
        joints[joint] = world[static_cast<size_t>(skeleton.joints[joint])];
}

// Runs action with the form as a constant, so that one pass over a pose decides it once.
template <class Action> void in_form(form math, const Action& action) noexcept {
    switch (math) {
    case form::two_step:
        action.template operator()<form::two_step>();
        return;
    case form::fused_fast:
        action.template operator()<form::fused_fast>();
        return;
    case form::fused_slow:
        action.template operator()<form::fused_slow>();
        return;
    }
}

} // namespace

void sample(const skeleton_data& skeleton, const clip_data& clip, float time, form math, std::span<pose> out) noexcept {
    in_form(math, [&]<form Form>() { sample_as<Form>(skeleton, clip, time, out); });
}

void composite(const layer_input& layer, form math, std::span<pose> composited) noexcept {
    in_form(math, [&]<form Form>() { composite_as<Form>(layer, composited); });
}

void blend_from(std::span<const pose> from, float amount, form math, std::span<pose> composited) noexcept {
    in_form(math, [&]<form Form>() {
        for (size_t node = 0; node < composited.size(); ++node)
            composited[node] = blend<Form>(from[node], composited[node], amount);
    });
}

void compose(const skeleton_data& skeleton, std::span<const pose> locals, form math, std::span<matrix> world,
             std::span<matrix> joints) noexcept {
    in_form(math, [&]<form Form>() { compose_as<Form>(skeleton, locals, world, joints); });
}

} // namespace khaoz::render::animation
