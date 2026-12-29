#include "pose_loops.hpp"

// Windows builds this file with clang-cl. Its object may define these four functions and no other code the linker sees.
namespace khaoz::render::animation::passes {

// The sine goes in as the address of the function, which the compiler resolves and inlines here.
KHAOZ_ANIMATION_FMA_TARGET void sample_fast(const pose* rest, const clip_view& clip, float time, pose* out,
                                            std::size_t nodes) noexcept {
    loops::sample<form::fused_fast>(slerp_trig::sine, rest, clip, time, out, nodes);
}

KHAOZ_ANIMATION_FMA_TARGET void composite_fast(const pose* sampled, const pose* reference, const float* mask,
                                               float weight, pose* composited, std::size_t nodes) noexcept {
    loops::composite<form::fused_fast>(slerp_trig::sine, sampled, reference, mask, weight, composited, nodes);
}

KHAOZ_ANIMATION_FMA_TARGET void blend_fast(const pose* from, float amount, pose* composited,
                                           std::size_t nodes) noexcept {
    loops::blend<form::fused_fast>(slerp_trig::sine, from, amount, composited, nodes);
}

KHAOZ_ANIMATION_FMA_TARGET void compose_fast(const hierarchy_view& skeleton, const pose* locals, matrix* world,
                                             matrix* joints) noexcept {
    loops::compose<form::fused_fast>(skeleton, locals, world, joints);
}

} // namespace khaoz::render::animation::passes
