#pragma once

#include "khaoz/khaoz_animation.h"

namespace khaoz::render::animation {

// Validates and computes every step before it writes any. Throws failure.
void step_batch(const khaoz_animation_batch& batch);

} // namespace khaoz::render::animation
