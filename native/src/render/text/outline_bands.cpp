#include "outline_bands.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>

namespace khaoz::render::text {
namespace {

contour_point moved(const contour_point& point, const contour_point& by) { return {point.x + by.x, point.y + by.y}; }

struct band {
    contour_point from;
    contour_point to;
    // From the edge to the outer side of its band.
    contour_point out;
    float length;
    contour_point outer_from;
    contour_point outer_to;
};

std::vector<band> bands_along(std::span<const contour_point> line, float width) {
    std::vector<band> result;
    for (size_t index = 0; index < line.size(); ++index) {
        const auto& from = line[index];
        const auto& to = line[(index + 1) % line.size()];
        if (from == to)
            continue;
        const float length = std::hypot(to.x - from.x, to.y - from.y);
        const contour_point out{(from.y - to.y) / length * width, (to.x - from.x) / length * width};
        result.push_back({from, to, out, length, moved(from, out), moved(to, out)});
    }
    return result;
}

} // namespace

void flat_outline::add(std::span<const contour_point> line) {
    points.insert(points.end(), line.begin(), line.end());
    counts.push_back(static_cast<int>(line.size()));
}

void add_bands(std::span<const contour_point> line, float width, flat_outline& parts) {
    // Browsers cut off a corner that would reach further than four times the width.
    constexpr float farthest = 4;
    auto bands = bands_along(line, width);
    for (size_t index = 0; index < bands.size(); ++index) {
        band& in = bands[(index + bands.size() - 1) % bands.size()];
        band& out = bands[index];
        const float turn = in.out.x * out.out.y - in.out.y * out.out.x;
        // One plus the cosine of the turn, times the width.
        const float straight = width + (in.out.x * out.out.x + in.out.y * out.out.y) / width;
        const contour_point meeting{out.from.x + (in.out.x + out.out.x) * width / straight,
                                    out.from.y + (in.out.y + out.out.y) * width / straight};
        if (turn > 0) {
            // Two bands that lie on each other would count a pixel at their border twice.
            if (std::min(in.length, out.length) * straight >= 2 * turn)
                in.outer_to = out.outer_from = meeting;
        } else if (turn < 0) {
            if (straight * farthest * farthest >= 2 * width)
                parts.add(std::array{out.from, in.outer_to, meeting, out.outer_from});
            else
                parts.add(std::array{out.from, in.outer_to, out.outer_from});
        }
    }
    for (const band& each : bands)
        parts.add(std::array{each.from, each.outer_from, each.outer_to, each.to});
}

} // namespace khaoz::render::text
