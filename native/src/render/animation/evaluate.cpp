#include "evaluate.hpp"
#include "pose_kernels.hpp"

#include <algorithm>
#include <cassert>
#include <cstddef>
#include <cstdint>
#include <span>

namespace khaoz::render::animation {
namespace {

using slerp_trig::sine_kernel;
using std::size_t;

struct key_position {
    uint32_t left;
    uint32_t right;
    float fraction;
};

KHAOZ_ANIMATION_INLINE key_position locate(const float* times, uint32_t count, float time, bool step) noexcept {
    if (count == 1 || time <= times[0])
        return {0, 0, 0.0F};
    if (time >= times[count - 1])
        return {count - 1, count - 1, 0.0F};
    // KeyframeMath's linear scan preserves its segment choice for unsorted times.
    uint32_t left = 0;
    while (left + 2 < count && times[left + 1] <= time)
        ++left;
    if (step)
        return {left, left, 0.0F};
    const float span = times[left + 1] - times[left];
    return {left, left + 1, span > 1e-9F ? (time - times[left]) / span : 0.0F};
}

template <form Form>
KHAOZ_ANIMATION_INLINE lanes::four sample_vector(const float* times, const frame_vec3* keys,
                                                 const khaoz_animation_channel& channel, float time) noexcept {
    if (channel.count == 0)
        return lanes::splat(0.0F);
    const auto at = locate(times + channel.first_time, channel.count, time, channel.step != 0);
    const frame_vec3* values = keys + channel.first_value;
    const auto left = lanes::load3(values[at.left].data());
    if (at.left == at.right)
        return left;
    return lanes::lerp<Form>(left, lanes::load3(values[at.right].data()), at.fraction);
}

template <form Form>
KHAOZ_ANIMATION_INLINE lanes::four sample_rotation(const float* times, const quaternion* keys,
                                                   const khaoz_animation_channel& channel, float time,
                                                   sine_kernel sine) noexcept {
    if (channel.count == 0)
        return lanes::set(0.0F, 0.0F, 0.0F, 1.0F);
    const auto at = locate(times + channel.first_time, channel.count, time, channel.step != 0);
    const quaternion* values = keys + channel.first_value;
    const auto left = lanes::load(values[at.left].data());
    if (at.left == at.right)
        return left;
    return kernels::normalize(kernels::slerp<Form>(left, lanes::load(values[at.right].data()), at.fraction, sine));
}

struct sample_pass {
    template <form Form>
    static KHAOZ_ANIMATION_INLINE void run(sine_kernel sine, const skeleton_data* skeleton, const clip_data* clip,
                                           float time, pose* out, size_t nodes) noexcept {
        const pose* rest = skeleton->rest.data();
        std::copy_n(rest, nodes, out);
        const auto* tracks = clip->tracks.data();
        const auto* times = clip->times.data();
        const auto* vectors = clip->vectors.data();
        const auto* rotations = clip->quaternions.data();
        for (size_t index = 0; index < clip->tracks.size(); ++index) {
            const khaoz_animation_track& track = tracks[index];
            if (track.node < 0)
                continue;
            const auto node = static_cast<size_t>(track.node);
            const pose& base = rest[node];
            const auto translation = (track.channels & KHAOZ_ANIMATION_CHANNEL_TRANSLATION) != 0
                                         ? sample_vector<Form>(times, vectors, track.translation, time)
                                         : lanes::load3(base.translation.data());
            const auto rotation = (track.channels & KHAOZ_ANIMATION_CHANNEL_ROTATION) != 0
                                      ? sample_rotation<Form>(times, rotations, track.rotation, time, sine)
                                      : lanes::load(base.rotation.data());
            const auto scale = (track.channels & KHAOZ_ANIMATION_CHANNEL_SCALE) != 0
                                   ? sample_vector<Form>(times, vectors, track.scale, time)
                                   : lanes::load3(base.scale.data());
            kernels::store_pose(out[node], {translation, rotation, scale});
        }
    }
};

struct composite_pass {
    template <form Form>
    static KHAOZ_ANIMATION_INLINE void run(sine_kernel sine, const pose* sampled, const pose* reference,
                                           const float* mask, float weight, pose* composited, size_t nodes) noexcept {
        for (size_t node = 0; node < nodes; ++node) {
            const float effective = mask == nullptr ? weight : weight * mask[node];
            if (effective <= 0.0F)
                continue;
            if (reference != nullptr)
                kernels::store_pose(composited[node],
                                    kernels::additive<Form>(kernels::load_pose(composited[node]),
                                                            kernels::load_pose(sampled[node]),
                                                            kernels::load_pose(reference[node]), effective, sine));
            else if (effective >= 1.0F)
                composited[node] = sampled[node];
            else
                kernels::store_pose(composited[node],
                                    kernels::blend<Form>(kernels::load_pose(composited[node]),
                                                         kernels::load_pose(sampled[node]), effective, sine));
        }
    }
};

struct blend_pass {
    template <form Form>
    static KHAOZ_ANIMATION_INLINE void run(sine_kernel sine, const pose* from, float amount, pose* composited,
                                           size_t nodes) noexcept {
        for (size_t node = 0; node < nodes; ++node)
            kernels::store_pose(composited[node],
                                kernels::blend<Form>(kernels::load_pose(from[node]),
                                                     kernels::load_pose(composited[node]), amount, sine));
    }
};

struct compose_pass {
    template <form Form>
    static KHAOZ_ANIMATION_INLINE void run(sine_kernel, const skeleton_data* skeleton, const pose* locals,
                                           matrix* world, matrix* joints, size_t nodes, size_t joint_count) noexcept {
        const int32_t* parents = skeleton->parents.data();
        for (size_t node = 0; node < nodes; ++node) {
            auto local = kernels::local_matrix(locals[node], Form != form::two_step);
            const int32_t parent = parents[node];
            if (parent >= 0)
                local =
                    lanes::multiply_matrix<Form>(local, lanes::load_matrix(world[static_cast<size_t>(parent)].data()));
            lanes::store_matrix(world[node].data(), local);
        }
        const int32_t* joint_nodes = skeleton->joints.data();
        for (size_t joint = 0; joint < joint_count; ++joint)
            joints[joint] = world[static_cast<size_t>(joint_nodes[joint])];
    }
};

template <class Pass, class... Args> KHAOZ_ANIMATION_FMA_TARGET void run_fused(Args... args) noexcept {
    // Resolve the sine call here, where the compiler can inline its AVX instructions.
    Pass::template run<form::fused_fast>(slerp_trig::sine, args...);
}

template <class Pass, class... Args> void in_form(form math, Args... args) noexcept {
    switch (math) {
    case form::two_step:
        Pass::template run<form::two_step>(nullptr, args...);
        return;
    case form::fused_fast:
        run_fused<Pass>(args...);
        return;
    case form::fused_slow:
        Pass::template run<form::fused_slow>(nullptr, args...);
        return;
    }
}

} // namespace

void sample(const skeleton_data& skeleton, const clip_data& clip, float time, form math, std::span<pose> out) noexcept {
    assert(out.size() == skeleton.rest.size() && clip.node_limit <= out.size());
    in_form<sample_pass>(math, &skeleton, &clip, time, out.data(), out.size());
}

void composite(const layer_input& layer, form math, std::span<pose> composited) noexcept {
    assert(layer.sampled.size() == composited.size());
    assert(layer.reference.empty() || layer.reference.size() == composited.size());
    assert(layer.mask == nullptr || layer.mask->weights.size() >= composited.size());
    const float* mask = layer.mask == nullptr ? nullptr : layer.mask->weights.data();
    const pose* reference = layer.reference.empty() ? nullptr : layer.reference.data();
    in_form<composite_pass>(math, layer.sampled.data(), reference, mask, layer.weight, composited.data(),
                            composited.size());
}

void blend_from(std::span<const pose> from, float amount, form math, std::span<pose> composited) noexcept {
    assert(from.size() == composited.size());
    in_form<blend_pass>(math, from.data(), amount, composited.data(), composited.size());
}

void compose(const skeleton_data& skeleton, std::span<const pose> locals, form math, std::span<matrix> world,
             std::span<matrix> joints) noexcept {
    assert(locals.size() == skeleton.parents.size() && world.size() == locals.size());
    assert(joints.size() == skeleton.joints.size());
    in_form<compose_pass>(math, &skeleton, locals.data(), world.data(), joints.data(), locals.size(), joints.size());
}

} // namespace khaoz::render::animation
