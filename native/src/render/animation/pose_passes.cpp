#include "pose_loops.hpp"

namespace khaoz::render::animation::passes {

void sample(form math, const pose* rest, const clip_view& clip, float time, pose* out, std::size_t nodes) noexcept {
    if (math == form::two_step)
        loops::sample<form::two_step>(nullptr, rest, clip, time, out, nodes);
    else
        loops::sample<form::fused_slow>(nullptr, rest, clip, time, out, nodes);
}

void composite(form math, const pose* sampled, const pose* reference, const float* mask, float weight, pose* composited,
               std::size_t nodes) noexcept {
    if (math == form::two_step)
        loops::composite<form::two_step>(nullptr, sampled, reference, mask, weight, composited, nodes);
    else
        loops::composite<form::fused_slow>(nullptr, sampled, reference, mask, weight, composited, nodes);
}

void blend(form math, const pose* from, float amount, pose* composited, std::size_t nodes) noexcept {
    if (math == form::two_step)
        loops::blend<form::two_step>(nullptr, from, amount, composited, nodes);
    else
        loops::blend<form::fused_slow>(nullptr, from, amount, composited, nodes);
}

void compose(form math, const int32_t* parents, const int32_t* joint_nodes, const pose* locals, matrix* world,
             matrix* joints, std::size_t nodes, std::size_t joint_count) noexcept {
    if (math == form::two_step)
        loops::compose<form::two_step>(parents, joint_nodes, locals, world, joints, nodes, joint_count);
    else
        loops::compose<form::fused_slow>(parents, joint_nodes, locals, world, joints, nodes, joint_count);
}

} // namespace khaoz::render::animation::passes
