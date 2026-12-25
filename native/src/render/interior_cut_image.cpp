#include "interior_cut_image.hpp"

#include <algorithm>
#include <array>
#include <cmath>

namespace khaoz::render {
namespace {

bool finite(const khaoz_render_interior_cut& cut) noexcept {
    const std::array lanes{cut.window_min[0], cut.window_min[1], cut.inverse_cell_size, cut.base_height,
                           cut.inverse_height_step};
    return std::ranges::all_of(lanes, [](float lane) { return std::isfinite(lane); });
}

} // namespace

void interior_cut_image::pack(const khaoz_render_interior_cut& cut, interior_field_lookup fields) noexcept {
    *this = {};
    const auto live = fields(cut.field_key);
    if (live.token == 0 || !finite(cut))
        return;
    field = live.token;
    window = {cut.window_min[0], cut.window_min[1], cut.inverse_cell_size, static_cast<float>(live.cells)};
    heights = {cut.base_height, cut.inverse_height_step, 0.0F, 0.0F};
}

void interior_cut_image::write(std::span<float, 8> lanes) const noexcept {
    std::ranges::copy(window, lanes.begin());
    std::ranges::copy(heights, lanes.begin() + 4);
}

} // namespace khaoz::render
