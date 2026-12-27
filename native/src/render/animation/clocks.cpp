#include "clocks.hpp"

#include <cmath>

namespace khaoz::render::animation {
namespace {

// Math.Clamp, which passes a NaN through.
float clamped(float value, float low, float high) noexcept {
    if (value < low)
        return low;
    return value > high ? high : value;
}

void retire(khaoz_animation_action& action) noexcept {
    action.weight = 0.0F;
    action.phase = KHAOZ_ANIMATION_PHASE_IDLE;
    action.flags &= ~static_cast<uint32_t>(KHAOZ_ANIMATION_ACTION_CANCELLING);
    ++action.generation;
}

void advance_action(khaoz_animation_action& action, float dt) noexcept {
    if ((action.flags & KHAOZ_ANIMATION_ACTION_CANCELLING) != 0) {
        action.cancel_elapsed += dt;
        const float done =
            action.cancel_duration <= 0.0F ? 1.0F : clamped(action.cancel_elapsed / action.cancel_duration, 0.0F, 1.0F);
        action.weight = action.cancel_from_weight * (1.0F - done);
        if (done >= 1.0F)
            retire(action);
        return;
    }

    action.elapsed += dt;
    const float time = action.elapsed;
    if (action.phase == KHAOZ_ANIMATION_PHASE_FADE_IN) {
        action.weight = action.fade_in <= 0.0F ? 1.0F : clamped(time / action.fade_in, 0.0F, 1.0F);
        if (time >= action.fade_in)
            action.phase = KHAOZ_ANIMATION_PHASE_SUSTAIN;
    }
    if (action.phase == KHAOZ_ANIMATION_PHASE_SUSTAIN) {
        action.weight = 1.0F;
        if (time >= action.fade_out_start && (action.flags & KHAOZ_ANIMATION_ACTION_HOLD) == 0)
            action.phase = KHAOZ_ANIMATION_PHASE_FADE_OUT;
    }
    if (action.phase == KHAOZ_ANIMATION_PHASE_FADE_OUT) {
        const float span = action.play_duration - action.fade_out_start;
        action.weight = span <= 0.0F ? 0.0F : clamped(1.0F - (time - action.fade_out_start) / span, 0.0F, 1.0F);
        if (time >= action.play_duration)
            retire(action);
    }
}

} // namespace

float wrap(float time, float duration) noexcept {
    if (duration <= 0.0F)
        return 0.0F;
    float wrapped = time - std::floor(time / duration) * duration;
    if (wrapped >= duration)
        wrapped -= duration;
    if (wrapped < 0.0F)
        wrapped += duration;
    return wrapped;
}

void advance_player(khaoz_animation_player& player, float dt, float speed_multiplier) noexcept {
    const float clip_dt = dt * speed_multiplier;
    player.to_time = (player.flags & KHAOZ_ANIMATION_PLAYER_LOOPS) != 0
                         ? wrap(player.to_time + clip_dt, player.to_duration)
                         : clamped(player.to_time + clip_dt, 0.0F, player.to_duration);
    if ((player.flags & KHAOZ_ANIMATION_PLAYER_BLENDING) == 0)
        return;

    player.from_time = wrap(player.from_time + clip_dt, player.from_duration);
    bool finished = true;
    if (player.blend_duration > 0.0F) {
        player.blend += dt / player.blend_duration;
        finished = player.blend >= 1.0F;
    }
    if (finished) {
        player.blend = 1.0F;
        player.flags &= ~static_cast<uint32_t>(KHAOZ_ANIMATION_PLAYER_BLENDING);
    }
}

void advance_stack(std::span<khaoz_animation_layer> layers, std::span<const uint32_t> order,
                   std::span<khaoz_animation_action> actions, float dt) noexcept {
    for (const uint32_t index : order) {
        khaoz_animation_layer& layer = layers[index];
        layer.time = wrap(layer.time + dt * layer.speed, layer.duration);
    }
    for (khaoz_animation_action& action : actions) {
        if (action.phase == KHAOZ_ANIMATION_PHASE_IDLE)
            continue;
        advance_action(action, dt);
        if (action.layer != KHAOZ_ANIMATION_NONE)
            layers[action.layer].weight = action.weight;
    }
}

} // namespace khaoz::render::animation
