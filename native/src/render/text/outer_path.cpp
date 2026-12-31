#include "outer_path.hpp"

#include <algorithm>
#include <cmath>
#include <cstddef>

namespace khaoz::render::text {
namespace {

struct edge {
    contour_point from;
    contour_point to;
    // From the edge to the path.
    contour_point out;
    float length;
};

std::vector<edge> edges_of(std::span<const contour_point> line, float distance) {
    std::vector<edge> result;
    for (size_t index = 0; index < line.size(); ++index) {
        const auto& from = line[index];
        const auto& to = line[(index + 1) % line.size()];
        if (from == to)
            continue;
        const float length = std::hypot(to.x - from.x, to.y - from.y);
        result.push_back(
            {from, to, {(from.y - to.y) / length * distance, (to.x - from.x) / length * distance}, length});
    }
    return result;
}

contour_point moved(const contour_point& point, const contour_point& by) { return {point.x + by.x, point.y + by.y}; }

} // namespace

contour path_around(std::span<const contour_point> line, float distance) {
    // Browsers cut off a corner that would reach further than four times the distance.
    constexpr float farthest = 4;
    const auto edges = edges_of(line, distance);
    contour path;
    for (size_t index = 0; index < edges.size(); ++index) {
        const edge& in = edges[index];
        const edge& out = edges[(index + 1) % edges.size()];
        const contour_point& corner = in.to;
        const float turn = in.out.x * out.out.y - in.out.y * out.out.x;
        // One plus the cosine of the turn, times the distance.
        const float straight = distance + (in.out.x * out.out.x + in.out.y * out.out.y) / distance;
        const contour_point meeting{corner.x + (in.out.x + out.out.x) * distance / straight,
                                    corner.y + (in.out.y + out.out.y) * distance / straight};
        const bool inwards = turn > 0;
        // Where the edges are long enough their paths simply meet. A loop would count a pixel at its border twice.
        if (inwards && std::min(in.length, out.length) * straight >= 2 * turn) {
            path.push_back(meeting);
            continue;
        }
        path.push_back(moved(corner, in.out));
        if (inwards)
            path.push_back(corner);
        else if (turn < 0 && straight * farthest * farthest >= 2 * distance)
            path.push_back(meeting);
        path.push_back(moved(corner, out.out));
    }
    return path;
}

} // namespace khaoz::render::text
