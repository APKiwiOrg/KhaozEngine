#pragma once

#include "storage.hpp"

#include <span>

namespace khaoz::render::animation {

// AnimationSampler.SampleInto: the rest pose with the clip's tracks at time over it. out holds one pose per node.
void sample(const skeleton_data& skeleton, const clip_data& clip, float time, form math, std::span<pose> out) noexcept;

// One layer of a stack over composited: LayeredAnimator's override and additive passes.
struct layer_input {
    std::span<const pose> sampled;
    // Empty for an override layer.
    std::span<const pose> reference;
    // Null for the whole skeleton. Otherwise at least one weight per node.
    const mask_data* mask{};
    float weight{};
};

void composite(const layer_input& layer, form math, std::span<pose> composited) noexcept;

// JointPose.Lerp for every node: composited becomes the blend from from to it. from has one pose per node.
void blend_from(std::span<const pose> from, float amount, form math, std::span<pose> composited) noexcept;

// Skeleton.ComposeInto: world holds one matrix per node and joints one per skin bone.
void compose(const skeleton_data& skeleton, std::span<const pose> locals, form math, std::span<matrix> world,
             std::span<matrix> joints) noexcept;

} // namespace khaoz::render::animation
