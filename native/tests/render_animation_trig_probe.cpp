#include "render_animation_trig_probe.hpp"

#include "render/animation/slerp_trig.hpp"

namespace khaoz::render::animation::trig_probe {

KHAOZ_ANIMATION_FMA_TARGET void sine(const float* input, float* value) noexcept {
    lanes::store(value, slerp_trig::sine(lanes::load(input)).value);
}

KHAOZ_ANIMATION_FMA_TARGET float arc_cosine(float input) noexcept { return slerp_trig::arc_cosine(input).value; }

} // namespace khaoz::render::animation::trig_probe
