#include "canvas_plan.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <cmath>

namespace khaoz::render::canvas {
namespace {

bool finite(float coordinate) { return std::isfinite(coordinate) && std::abs(coordinate) <= coordinate_limit; }

} // namespace

void plan::read(std::span<const khaoz_canvas_row> rows) {
    const khaoz::fp::FpScope fp;
    instances_.clear();
    instances_.reserve(rows.size());
    for (uint32_t index = 0; index < rows.size(); ++index) {
        const auto& row = rows[index];
        if (row.kind != KHAOZ_CANVAS_BOX)
            throw input_failure{KHAOZ_CANVAS_REASON_KIND, index};
        if (!std::ranges::all_of(row.bounds, finite) || !std::ranges::all_of(row.color, finite))
            throw input_failure{KHAOZ_CANVAS_REASON_NONFINITE, index};
        const auto [x, y, width, height] = row.bounds;
        if (width < 0 || height < 0)
            throw input_failure{KHAOZ_CANVAS_REASON_NEGATIVE_SIZE, index};
        if (width > 0 && height > 0)
            instances_.push_back(
                {{x, y, x + width, y + height}, {row.color[0], row.color[1], row.color[2], row.color[3]}});
    }
}

} // namespace khaoz::render::canvas
