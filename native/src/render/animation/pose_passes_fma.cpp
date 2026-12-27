#include "pose_loops.hpp"

// Windows builds this file with /arch:AVX2, so it holds only code that runs after the processor was asked.
// The object of this file may define these four functions and nothing else the linker can see.
namespace khaoz::render::animation::passes {

// GCC and Clang take the sine as the address of the function, which they resolve and inline here.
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
