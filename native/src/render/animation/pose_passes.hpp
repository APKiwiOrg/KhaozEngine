#pragma once

#include "khaoz/khaoz_animation.h"
#include "pose_math.hpp"

#include <cstddef>
#include <cstdint>

// The four loops of the evaluator. Windows builds the file of the fast fused form with clang-cl, so only pointers,
// counts and plain structs cross.
namespace khaoz::render::animation::passes {

// A published clip without its containers.
struct clip_view {
    const khaoz_animation_track* tracks;
    std::size_t track_count;
    const float* times;
    const frame_vec3* vectors;
    const quaternion* rotations;
};

// A published skeleton's parents and skin joints without their containers.
struct hierarchy_view {
    const int32_t* parents;
    std::size_t nodes;
    const int32_t* joints;
    std::size_t joint_count;
};

// The two-step or the slow fused form, in pose_passes.cpp.
void sample(form math, const pose* rest, const clip_view& clip, float time, pose* out, std::size_t nodes) noexcept;
void composite(form math, const pose* sampled, const pose* reference, const float* mask, float weight, pose* composited,
               std::size_t nodes) noexcept;
void blend(form math, const pose* from, float amount, pose* composited, std::size_t nodes) noexcept;
void compose(form math, const hierarchy_view& skeleton, const pose* locals, matrix* world, matrix* joints) noexcept;

// The fast fused form, in pose_passes_fma.cpp. Only for a processor that lanes::form_for answers with fused_fast.
void sample_fast(const pose* rest, const clip_view& clip, float time, pose* out, std::size_t nodes) noexcept;
void composite_fast(const pose* sampled, const pose* reference, const float* mask, float weight, pose* composited,
                    std::size_t nodes) noexcept;
void blend_fast(const pose* from, float amount, pose* composited, std::size_t nodes) noexcept;
void compose_fast(const hierarchy_view& skeleton, const pose* locals, matrix* world, matrix* joints) noexcept;

} // namespace khaoz::render::animation::passes
