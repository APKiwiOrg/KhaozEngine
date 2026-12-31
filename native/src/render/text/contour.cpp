#include "contour.hpp"

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <span>

namespace khaoz::render::text {
namespace {

struct edge {
    contour_point from;
    contour_point to;
    // Its direction, one long.
    float x;
    float y;
    // Cleared for an edge that has no length left after the move.
    bool stays{true};
};

edge between(const contour_point& from, const contour_point& to) {
    const float x = to.x - from.x;
    const float y = to.y - from.y;
    const float length = std::hypot(x, y);
    return {from, to, x / length, y / length};
}

// Positive for a turn to the left, which is an inner corner of the ink.
float turn(const edge& in, const edge& out) { return in.x * out.y - in.y * out.x; }

// Where two edges meet after both moved outwards.
contour_point meeting(const edge& in, const edge& out, float distance) {
    if (in.to == out.from) {
        // An outer corner sharper than this is cut off at twice the distance.
        constexpr float sharpest = 0.5F;
        const float straight = 1 + in.x * out.x + in.y * out.y;
        const float reach = distance / (turn(in, out) > 0 ? straight : std::max(straight, sharpest));
        return {out.from.x - (in.y + out.y) * reach, out.from.y + (in.x + out.x) * reach};
    }
    const contour_point start{in.from.x - in.y * distance, in.from.y + in.x * distance};
    const float x = out.from.x - out.y * distance - start.x;
    const float y = out.from.y + out.x * distance - start.y;
    const float along = (x * out.y - y * out.x) / turn(in, out);
    return {start.x + in.x * along, start.y + in.y * along};
}

class moved_edges {
  public:
    moved_edges(std::span<const contour_point> corners, float distance) : distance_(distance) {
        for (size_t index = 0; index < corners.size(); ++index)
            edges_.push_back(between(corners[index], corners[(index + 1) % corners.size()]));
        while (drop_one()) {
        }
    }

    // The place of the corner at which this edge starts.
    [[nodiscard]] contour_point corner(size_t index) const {
        const size_t out = edges_[index].stays ? index : after(index);
        return meeting(edges_[before(index)], edges_[out], distance_);
    }

  private:
    [[nodiscard]] size_t after(size_t index) const {
        do
            index = (index + 1) % edges_.size();
        while (!edges_[index].stays);
        return index;
    }

    [[nodiscard]] size_t before(size_t index) const {
        do
            index = (index + edges_.size() - 1) % edges_.size();
        while (!edges_[index].stays);
        return index;
    }

    // An edge between two inner corners gets shorter. When nothing is left of it, its neighbours meet.
    bool drop_one() {
        constexpr float parallel = 0.1F;
        if (std::ranges::count_if(edges_, &edge::stays) <= 3)
            return false;
        for (size_t index = 0; index < edges_.size(); ++index) {
            edge& here = edges_[index];
            if (!here.stays)
                continue;
            const edge& in = edges_[before(index)];
            const edge& out = edges_[after(index)];
            if (turn(in, out) < parallel)
                continue;
            const auto start = meeting(in, here, distance_);
            const auto end = meeting(here, out, distance_);
            if ((end.x - start.x) * here.x + (end.y - start.y) * here.y < 0) {
                here.stays = false;
                return true;
            }
        }
        return false;
    }

    std::vector<edge> edges_;
    float distance_;
};

} // namespace

void grow(contour& points, float distance) {
    contour corners;
    for (const contour_point& point : points)
        if (corners.empty() || point != corners.back())
            corners.push_back(point);
    while (corners.size() > 1 && corners.back() == corners.front())
        corners.pop_back();
    if (corners.size() < 3)
        return;

    const moved_edges edges{corners, distance};
    size_t corner = 0;
    for (contour_point& point : points) {
        if (point != corners[corner])
            corner = (corner + 1) % corners.size();
        point = edges.corner(corner);
    }
}

} // namespace khaoz::render::text
