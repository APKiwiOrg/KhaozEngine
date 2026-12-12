#include "directional_cascade_images.hpp"

#include <algorithm>

namespace khaoz::render {

cascade_receiver_tail pack_cascade_receivers(const cascade_fits& fits,
                                             const khaoz_render_shadow_settings& settings) noexcept {
    cascade_receiver_tail result{};
    if (fits.count == 0)
        return result;

    for (uint32_t i = 0; i < KHAOZ_RENDER_MAX_CASCADES; ++i) {
        // Both candidate backends use the CPU-authored zero-to-one clip range and Y orientation.
        const auto& matrix = i < fits.count ? fits.matrices[i] : cascade_matrix_identity;
        std::ranges::copy(matrix, result.begin() + static_cast<std::ptrdiff_t>(i) * 16);
        if (i < fits.count)
            result[72 + i] =
                cascade_texel_size(fits.radii[i], settings.resolution) * std::max(0.0F, settings.normal_offset);
    }

    result[64] = static_cast<float>(fits.count);
    result[65] = settings.strength;
    result[66] = settings.constant_bias;
    result[67] = settings.slope_bias;
    result[68] = 1.0F / static_cast<float>(settings.resolution);
    result[69] = fits.count > 1 ? std::max(settings.max_distance, settings.near_distance) : settings.near_distance;
    result[70] = 0.12F;
    result[71] = std::clamp(settings.blend, 0.0F, 0.49F);
    return result;
}

void pack_cascade_depth(cascade_depth_image& image, const cascade_fits& fits, uint32_t resolution,
                        const float (&origin)[3], bool fused_transforms) noexcept {
    for (uint32_t i = 0; i < fits.count; ++i) {
        const auto first = i * (cascade_depth_slot_bytes / sizeof(float));
        const auto matrix = cascade_column(fits.matrices[i], {.index = i, .count = fits.count}, fused_transforms);
        std::ranges::copy(matrix, image.begin() + first);
        std::ranges::copy(origin, image.begin() + first + 16);
        const float texel = cascade_texel_size(fits.radii[i], resolution);
        image[first + 20] = std::min(6.0F, 1.0F / std::max(4.0F * texel, 1e-6F));
    }
}

} // namespace khaoz::render
