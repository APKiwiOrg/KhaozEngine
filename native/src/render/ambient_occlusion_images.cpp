#include "ambient_occlusion_images.hpp"

#include <algorithm>
#include <cmath>

namespace khaoz::render {

void ambient_occlusion_image::pack(const khaoz_render_ambient_occlusion& settings, const khaoz_render_frame_view& view,
                                   const khaoz_render_post_settings& post) noexcept {
    constexpr float projection_kind_epsilon = 1e-5F;
    frame = {};
    requested = settings.strength != 0.0F;
    valid = settings.strength > 0.0F && settings.strength <= 1.0F && settings.radius > 0.0F &&
            std::isfinite(settings.radius);
    draws = requested && settings.has_inverse_projection != 0;
    if (!draws)
        return;
    const auto& projection = view.projection;
    const float depth_scale = std::abs(projection[11]);
    const bool orthographic =
        depth_scale <= projection_kind_epsilon && std::abs(projection[15]) > projection_kind_epsilon;
    std::ranges::copy(settings.inverse_projection, frame.begin());
    std::ranges::copy(view.view, frame.begin() + 16);
    frame[32] = std::abs(projection[0]) * static_cast<float>(view.internal_width) * 0.5F;
    frame[33] = std::abs(projection[5]) * static_cast<float>(view.internal_height) * 0.5F;
    frame[34] = orthographic ? 0.0F : depth_scale;
    frame[36] = settings.radius;
    frame[37] = settings.strength;
    // The opaque pass clears the depth image to the background, and its red channel is the uncovered depth.
    frame[38] = post.clear_color[0];
}

bool ambient_occlusion_image::image(uint32_t kind, std::span<const std::byte>& bytes) const noexcept {
    if (kind != KHAOZ_RENDER_IMAGE_AMBIENT_OCCLUSION)
        return false;
    if (draws)
        bytes = std::as_bytes(std::span{frame});
    return true;
}

} // namespace khaoz::render
