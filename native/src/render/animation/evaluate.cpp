#include "evaluate.hpp"
#include "pose_passes.hpp"

#include <cassert>

namespace khaoz::render::animation {

void sample(const skeleton_data& skeleton, const clip_data& clip, float time, form math, std::span<pose> out) noexcept {
    assert(out.size() == skeleton.rest.size() && clip.node_limit <= out.size());
    const passes::clip_view view{clip.tracks.data(), clip.tracks.size(), clip.times.data(), clip.vectors.data(),
                                 clip.quaternions.data()};
    if (math == form::fused_fast)
        passes::sample_fast(skeleton.rest.data(), view, time, out.data(), out.size());
    else
        passes::sample(math, skeleton.rest.data(), view, time, out.data(), out.size());
}

void composite(const layer_input& layer, form math, std::span<pose> composited) noexcept {
    assert(layer.sampled.size() == composited.size());
    assert(layer.reference.empty() || layer.reference.size() == composited.size());
    assert(layer.mask == nullptr || layer.mask->weights.size() >= composited.size());
    const float* mask = layer.mask == nullptr ? nullptr : layer.mask->weights.data();
    const pose* reference = layer.reference.empty() ? nullptr : layer.reference.data();
    if (math == form::fused_fast)
        passes::composite_fast(layer.sampled.data(), reference, mask, layer.weight, composited.data(),
                               composited.size());
    else
        passes::composite(math, layer.sampled.data(), reference, mask, layer.weight, composited.data(),
                          composited.size());
}

void blend_from(std::span<const pose> from, float amount, form math, std::span<pose> composited) noexcept {
    assert(from.size() == composited.size());
    if (math == form::fused_fast)
        passes::blend_fast(from.data(), amount, composited.data(), composited.size());
    else
        passes::blend(math, from.data(), amount, composited.data(), composited.size());
}

void compose(const skeleton_data& skeleton, std::span<const pose> locals, form math, std::span<matrix> world,
             std::span<matrix> joints) noexcept {
    assert(locals.size() == skeleton.parents.size() && world.size() == locals.size());
    assert(joints.size() == skeleton.joints.size());
    if (math == form::fused_fast)
        passes::compose_fast(skeleton.parents.data(), skeleton.joints.data(), locals.data(), world.data(),
                             joints.data(), locals.size(), joints.size());
    else
        passes::compose(math, skeleton.parents.data(), skeleton.joints.data(), locals.data(), world.data(),
                        joints.data(), locals.size(), joints.size());
}

} // namespace khaoz::render::animation
