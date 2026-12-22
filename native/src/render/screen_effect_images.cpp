#include "screen_effect_images.hpp"

#include <algorithm>
#include <cstring>

namespace khaoz::render {

void distortion_images::pack(const khaoz_render_frame_view& view, const khaoz_render_post_settings& post,
                             const std::array<float, 16>& display, const khaoz_render_distortion_settings& settings,
                             std::span<const std::byte> sprites) {
    static_assert(sizeof(instance) == sizeof(khaoz_render_distortion_sprite));
    instances.resize(sprites.size() / sizeof(khaoz_render_distortion_sprite));
    divisor = settings.divisor;
    if (instances.empty())
        return;
    std::ranges::copy(display, frame.begin());
    std::ranges::copy(settings.inverse_view_projection, frame.begin() + 16);
    std::ranges::copy(settings.camera_right, frame.begin() + 32);
    std::ranges::copy(settings.camera_up, frame.begin() + 36);
    for (std::size_t axis = 0; axis < 3; ++axis)
        frame[40 + axis] = view.camera_position[axis] - view.render_origin[axis];
    frame[43] = view.effect_time_seconds;
    frame[44] = settings.soft_fade <= 0.0F ? 0.0F : settings.soft_fade;
    frame[45] = divisor == 2 ? 1.0F : 0.0F;
    frame[46] = post.clear_color[0];
    frame[47] = static_cast<float>(divisor);

    for (auto& row : instances) {
        khaoz_render_distortion_sprite sprite{};
        std::memcpy(&sprite, sprites.data(), sizeof(sprite));
        sprites = sprites.subspan(sizeof(sprite));
        row = {sprite.position[0] - view.render_origin[0],
               sprite.position[1] - view.render_origin[1],
               sprite.position[2] - view.render_origin[2],
               sprite.size,
               static_cast<float>(sprite.shape),
               sprite.shape_param,
               sprite.life_norm,
               sprite.seed,
               sprite.strength,
               sprite.rotation,
               static_cast<float>(sprite.orientation),
               sprite.soft_fade_scale <= 0.0F ? 1.0F : sprite.soft_fade_scale};
    }
}

bool distortion_images::image(uint32_t kind, std::span<const std::byte>& bytes) const noexcept {
    switch (kind) {
    case KHAOZ_RENDER_IMAGE_DISTORTION_FRAME:
        bytes = std::as_bytes(std::span{frame});
        break;
    case KHAOZ_RENDER_IMAGE_DISTORTION_INSTANCES:
        bytes = std::as_bytes(std::span{instances});
        break;
    case KHAOZ_RENDER_IMAGE_DISTORTION_APPLY:
        bytes = std::as_bytes(std::span{apply});
        break;
    default:
        return false;
    }
    if (instances.empty())
        bytes = {};
    return true;
}

void transition_image::pack(const frame_target_key& targets, const khaoz_render_transition_settings& settings,
                            const transition_history& previous, bool resolving) noexcept {
    auto source = previous.source;
    // Managed adds and drops the internal bloom images in place while a frame resolves, so the color survives.
    if (resolving)
        source.bloom = targets.bloom;
    const bool snapshot_fits =
        source.width == targets.width && source.height == targets.height && source.output.color == targets.output.color;
    // The managed renderer replaces its color target and snapshot while preparing, recorded or not.
    prepared = previous;
    prepared.source = targets;
    prepared.resolved = previous.resolved && source == targets;
    prepared.frozen_valid = previous.frozen_valid && snapshot_fits;
    active = settings.active != 0;
    const bool frozen = active && settings.style == KHAOZ_RENDER_TRANSITION_FROZEN_CROSSFADE;
    supported = settings.active == 1 && (settings.style == KHAOZ_RENDER_TRANSITION_SOLID || frozen);
    const bool continuing = previous.frozen_active && previous.reset_generation == settings.reset_generation;
    capture = frozen && !continuing && prepared.resolved;
    const bool valid = capture || (frozen && continuing && prepared.frozen_valid);
    next = {targets, settings.reset_generation, true, frozen, valid};
    draw = active && settings.cover > 0.0F;
    if (valid)
        uniform = {settings.cover, 0, 0, 0};
    else if (frozen)
        uniform = {0, 0, 0, settings.cover};
    else
        uniform = {settings.color[0], settings.color[1], settings.color[2], settings.cover * settings.color[3]};
}

bool transition_image::image(uint32_t kind, std::span<const std::byte>& bytes) const noexcept {
    const bool crossfade = kind == KHAOZ_RENDER_IMAGE_TRANSITION_CROSSFADE;
    if (!crossfade && kind != KHAOZ_RENDER_IMAGE_TRANSITION_SOLID)
        return false;
    if (draw && crossfade == next.frozen_valid)
        bytes = std::as_bytes(std::span{uniform});
    return true;
}

} // namespace khaoz::render
