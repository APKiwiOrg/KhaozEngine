#pragma once

#include "khaoz/khaoz_animation.h"
#include "pose_math.hpp"

#include <atomic>
#include <cstdint>
#include <memory>
#include <vector>

namespace khaoz::render::animation {

// Contents are immutable once published. A replace publishes a new object under the old token.
struct skeleton_data {
    std::vector<int32_t> parents;
    std::vector<pose> rest;
    std::vector<int32_t> joints;
};

struct clip_data {
    std::vector<khaoz_animation_track> tracks;
    std::vector<float> times;
    std::vector<frame_vec3> vectors;
    std::vector<quaternion> quaternions;
    // One past the highest node a track is bound to.
    uint32_t node_limit{};
};

struct mask_data {
    std::vector<float> weights;
};

// The scratch and the kept pose of one player or stack. busy guards every other member.
struct animator_data {
    animator_data(khaoz_animation_token skeleton_token, lanes::form fused_form) noexcept
        : skeleton(skeleton_token), math(fused_form) {}

    const khaoz_animation_token skeleton;
    const lanes::form math;
    std::atomic_flag busy;
    uint64_t revision{};

    // The pose of the last step that asked for one, kept for readers that do not copy it out.
    std::vector<pose> locals;
    std::vector<matrix> world;
    std::vector<matrix> joints;

    std::vector<pose> next_locals;
    std::vector<matrix> next_world;
    std::vector<matrix> next_joints;
    std::vector<pose> layer_scratch;
};

std::shared_ptr<const skeleton_data> read_skeleton(const khaoz_animation_skeleton_desc& desc);
std::shared_ptr<const clip_data> read_clip(const khaoz_animation_clip_desc& desc);
std::shared_ptr<const mask_data> read_mask(const khaoz_animation_mask_desc& desc);

} // namespace khaoz::render::animation
