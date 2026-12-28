#pragma once

#include "khaoz/khaoz_animation.h"

#include <span>

namespace khaoz::render::animation {

// The time rules of AnimationPlayer.Update and LayeredAnimator.Update, in binary32 and in their order.

// AnimationSampler.Wrap.
float wrap(float time, float duration) noexcept;

void advance_player(khaoz_animation_player& player, float dt, float speed_multiplier) noexcept;

// Layer times, once for every place in the order, then the actions, which write their layers' weights.
void advance_stack(std::span<khaoz_animation_layer> layers, std::span<const uint32_t> order,
                   std::span<khaoz_animation_action> actions, float dt) noexcept;

} // namespace khaoz::render::animation
