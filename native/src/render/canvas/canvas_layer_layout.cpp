#include "canvas_layer_layout.hpp"

#include "canvas_primitive.hpp"

#include <algorithm>
#include <cmath>

namespace khaoz::render::canvas {

bool translation_only(const transform& matrix) noexcept {
    return axis_aligned(matrix) && matrix.x[0] == 1 && matrix.y[1] == 1;
}

std::optional<layer_layout> crop_layer(const layer_region& region, const transform& display, uint32_t pixel_limit) {
    const auto& [bounds, available] = region;
    const auto inverse = display.inverse();
    const auto visible = intersect({display.enclosing(bounds), available});
    if (!inverse || !has_area(visible))
        return std::nullopt;
    const auto pixels = [pixel_limit](float scaled_extent) {
        return static_cast<uint32_t>(std::clamp(std::ceil(scaled_extent), 1.0F, static_cast<float>(pixel_limit)));
    };
    if (axis_aligned(display)) {
        const auto x = 2 * std::floor(visible[0] * 0.5F);
        const auto y = 2 * std::floor(visible[1] * 0.5F);
        const layer_size size{pixels(visible[2] - x), pixels(visible[3] - y)};
        auto content = display;
        content.x[2] -= x;
        content.y[2] -= y;
        return layer_layout{
            {x, y, x + static_cast<float>(size.width), y + static_cast<float>(size.height)}, content, size, true};
    }
    const auto crop = intersect({inverse->enclosing(visible), bounds});
    if (!has_area(crop))
        return std::nullopt;

    const auto width = crop[2] - crop[0];
    const auto height = crop[3] - crop[1];
    const layer_size size{pixels(width * std::hypot(display.x[0], display.y[0])),
                          pixels(height * std::hypot(display.x[1], display.y[1]))};
    const auto scale_x = static_cast<float>(size.width) / width;
    const auto scale_y = static_cast<float>(size.height) / height;
    return layer_layout{crop, {{scale_x, 0, -crop[0] * scale_x, 0}, {0, scale_y, -crop[1] * scale_y, 0}}, size};
}

} // namespace khaoz::render::canvas
