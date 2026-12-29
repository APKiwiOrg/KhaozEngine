#include "water_polygon.hpp"

#include "paint_clip.hpp"

#include <algorithm>
#include <memory_resource>
#include <ranges>

namespace khaoz::worlddata::map::water_geometry {
namespace {

using paint::arithmetic;

bool owns(arithmetic& math, wide_xz from, wide_xz to) {
    const auto direction = math.compare(to.z, from.z);
    return direction < 0 || (direction == 0 && math.compare(to.x, from.x) > 0);
}

bool vertex_owns(arithmetic& math, wide_xz previous, wide_xz vertex, wide_xz next) {
    const auto turn = math.cross(previous, vertex, next).sign();
    const auto incoming = owns(math, previous, vertex);
    const auto outgoing = owns(math, vertex, next);
    if (turn == 0)
        return incoming;
    return turn > 0 ? incoming && outgoing : incoming || outgoing;
}

bool contains_coordinate(arithmetic& math, const wide_rational& a, const wide_rational& b, const wide_rational& p) {
    return math.compare(a, b) <= 0 ? math.compare(a, p) <= 0 && math.compare(p, b) <= 0
                                   : math.compare(b, p) <= 0 && math.compare(p, a) <= 0;
}

wide_rational area_prefix(arithmetic& math, std::span<const wide_xz> ring, std::size_t start, std::size_t count) {
    if (count > 32) {
        const auto middle = count / 2;
        const auto left = area_prefix(math, ring, start, middle);
        const auto right = area_prefix(math, ring, start + middle, count - middle);
        return math.add(left, right);
    }

    wide_rational area;
    for (std::size_t i = start; i < start + count; ++i) {
        const auto& from = ring[i];
        const auto& to = ring[(i + 1) % ring.size()];
        area = math.subtract(math.add(area, math.multiply(from.x, to.z)), math.multiply(to.x, from.z));
    }
    return area;
}

wide_rational area_twice(arithmetic& math, std::span<const wide_xz> ring) {
    return area_prefix(math, ring, 0, ring.size());
}

wide_rational lerp(arithmetic& math, const wide_rational& from, const wide_rational& to, const wide_rational& t) {
    return math.add(from, math.multiply(t, math.subtract(to, from)));
}

template <typename Point, typename Side, typename Cross>
std::vector<Point> clip(std::span<const Point> polygon, Side side, Cross cross) {
    if (polygon.empty())
        return {};
    std::vector<Point> output;
    output.reserve(polygon.size() + 1);
    auto distance = side(polygon.front());
    const auto start = distance;
    for (std::size_t i = 0; i < polygon.size(); ++i) {
        const auto next = (i + 1) % polygon.size();
        const auto next_distance = next == 0 ? start : side(polygon[next]);
        if (distance.sign() >= 0)
            output.push_back(polygon[i]);
        if (distance.sign() * next_distance.sign() < 0)
            output.push_back(cross(polygon[i], polygon[next], distance, next_distance));
        distance = next_distance;
    }
    return output;
}

std::vector<wide_xz> clip_edge(arithmetic& math, std::span<const wide_xz> ring, const wide_xz& from, const wide_xz& to,
                               bool inside) {
    return clip(
        ring,
        [&](const wide_xz& point) {
            auto distance = math.cross(from, to, point);
            return inside ? distance : distance.negate();
        },
        [&](const wide_xz& a, const wide_xz& b, const wide_rational& sa, const wide_rational& sb) {
            const auto t = math.divide(sa, math.subtract(sa, sb));
            return wide_xz{lerp(math, a.x, b.x, t), lerp(math, a.z, b.z, t)};
        });
}

std::vector<wide_xz> intersect(arithmetic& math, convex_pair input) {
    std::vector<wide_xz> result(input.subject.begin(), input.subject.end());
    const auto clipper = input.clipper;
    for (std::size_t i = 0; i < clipper.size() && !result.empty(); ++i) {
        const auto& from = clipper[i];
        const auto& to = clipper[(i + 1) % clipper.size()];
        if (from != to)
            result = clip_edge(math, result, from, to, true);
    }
    return result;
}

void orient_counterclockwise(arithmetic& math, convex_pair& input, std::vector<wide_xz>& flipped) {
    if (area_twice(math, input.clipper).sign() < 0) {
        flipped.assign(input.clipper.rbegin(), input.clipper.rend());
        input.clipper = flipped;
    }
}

template <typename Point> void retain(water_exact_storage& storage, std::vector<Point>& points) {
    for (auto& point : points)
        point = storage.keep(point);
}

} // namespace

bool edge_owns(wide_xz from, wide_xz to) {
    arithmetic math(*std::pmr::new_delete_resource());
    return owns(math, from, to);
}

bool ring_contains(std::span<const wide_xz> ring, wide_xz point) {
    arithmetic math(*std::pmr::new_delete_resource());
    std::int32_t winding = 0;
    for (std::size_t i = 0; i < ring.size(); ++i) {
        const auto& a = ring[i];
        const auto& b = ring[(i + 1) % ring.size()];
        if (point == a)
            return vertex_owns(math, ring[i == 0 ? ring.size() - 1 : i - 1], a, b);
        const auto side = math.cross(a, b, point).sign();
        if (side == 0 && point != b && contains_coordinate(math, a.x, b.x, point.x) &&
            contains_coordinate(math, a.z, b.z, point.z))
            return owns(math, a, b);
        if (math.compare(a.z, point.z) <= 0) {
            if (math.compare(b.z, point.z) > 0 && side > 0)
                ++winding;
        } else if (math.compare(b.z, point.z) <= 0 && side < 0) {
            --winding;
        }
    }
    return winding != 0;
}

bool is_collinear(std::span<const wide_xz> ring) {
    if (ring.empty())
        return true;
    const auto first = ring.front();
    const auto different = std::ranges::find_if(ring, [&](const auto& point) { return point != first; });
    if (different == ring.end())
        return true;
    arithmetic math(*std::pmr::new_delete_resource());
    return std::ranges::all_of(ring,
                               [&](const auto& point) { return math.cross(first, *different, point).sign() == 0; });
}

wide_rational signed_area(water_exact_storage& storage, std::span<const wide_xz> ring) {
    arithmetic math(*std::pmr::new_delete_resource());
    return storage.keep(math.divide(area_twice(math, ring), wide_rational::from(2)));
}

std::vector<wide_xz> clip_to_rect(water_exact_storage& storage, std::span<const wide_xz> ring, const bounds& box) {
    arithmetic math(*std::pmr::new_delete_resource());
    const auto cross = [&](const wide_xz& a, const wide_xz& b, const wide_rational& sa, const wide_rational& sb) {
        const auto t = math.divide(sa, math.subtract(sa, sb));
        return wide_xz{lerp(math, a.x, b.x, t), lerp(math, a.z, b.z, t)};
    };
    auto result = clip(ring, [&](wide_xz point) { return math.subtract(point.x, box.minimum.x); }, cross);
    result = clip(
        std::span<const wide_xz>(result), [&](wide_xz point) { return math.subtract(box.maximum.x, point.x); }, cross);
    result = clip(
        std::span<const wide_xz>(result), [&](wide_xz point) { return math.subtract(point.z, box.minimum.z); }, cross);
    result = clip(
        std::span<const wide_xz>(result), [&](wide_xz point) { return math.subtract(box.maximum.z, point.z); }, cross);
    if (result.size() < 3 || area_twice(math, result).sign() == 0)
        return {};
    retain(storage, result);
    return result;
}

std::vector<wide_xz> clip_convex(water_exact_storage& storage, convex_pair input) {
    arithmetic math(*std::pmr::new_delete_resource());
    auto result = intersect(math, input);
    retain(storage, result);
    return result;
}

std::vector<wide_xz> clip_to_convex(water_exact_storage& storage, convex_pair input) {
    arithmetic math(*std::pmr::new_delete_resource());
    std::vector<wide_xz> flipped;
    orient_counterclockwise(math, input, flipped);
    auto result = intersect(math, input);
    if (result.size() < 3 || area_twice(math, result).sign() <= 0)
        return {};
    retain(storage, result);
    return result;
}

std::vector<std::vector<wide_xz>> subtract_convex(water_exact_storage& storage, convex_pair input) {
    arithmetic math(*std::pmr::new_delete_resource());
    std::vector<wide_xz> flipped;
    orient_counterclockwise(math, input, flipped);
    const auto source_box = paint::polygon_bounds(math, input.subject);
    const auto clip_box = paint::polygon_bounds(math, input.clipper);
    std::vector<std::vector<wide_xz>> result;
    if (!paint::overlaps(math, source_box, clip_box) || area_twice(math, intersect(math, input)).sign() <= 0) {
        auto& whole = result.emplace_back(input.subject.begin(), input.subject.end());
        retain(storage, whole);
        return result;
    }

    std::vector<wide_xz> rest(input.subject.begin(), input.subject.end());
    for (std::size_t i = 0; i < input.clipper.size(); ++i) {
        const auto& from = input.clipper[i];
        const auto& to = input.clipper[(i + 1) % input.clipper.size()];
        if (from == to)
            continue;
        auto beyond = clip_edge(math, rest, from, to, false);
        if (beyond.size() >= 3 && area_twice(math, beyond).sign() > 0) {
            retain(storage, beyond);
            result.push_back(std::move(beyond));
        }
        rest = clip_edge(math, rest, from, to, true);
        if (rest.size() < 3 || area_twice(math, rest).sign() <= 0)
            break;
    }
    return result;
}

std::optional<interval> chord_at(water_exact_storage& storage, std::span<const wide_xz> ring, const wide_rational& z) {
    arithmetic math(*std::pmr::new_delete_resource());
    std::optional<interval> extent;
    const auto include = [&](const wide_rational& x) {
        if (!extent) {
            extent = interval{x, x};
            return;
        }
        if (math.compare(x, extent->minimum) < 0)
            extent->minimum = x;
        if (math.compare(x, extent->maximum) > 0)
            extent->maximum = x;
    };
    for (std::size_t i = 0; i < ring.size(); ++i) {
        const auto& a = ring[i];
        const auto& b = ring[(i + 1) % ring.size()];
        const auto from = math.compare(a.z, z);
        const auto to = math.compare(b.z, z);
        if (from == 0)
            include(a.x);
        if (from * to < 0)
            include(lerp(math, a.x, b.x, math.divide(math.subtract(z, a.z), math.subtract(b.z, a.z))));
    }
    if (!extent)
        return std::nullopt;
    return interval{storage.keep(extent->minimum), storage.keep(extent->maximum)};
}

height_split split_at_height(water_exact_storage& storage, std::span<const wide_point> polygon,
                             const wide_rational& level) {
    arithmetic math(*std::pmr::new_delete_resource());
    bool above = false;
    bool below = false;
    for (const auto& point : polygon) {
        const auto side = math.compare(point.y, level);
        above |= side > 0;
        below |= side < 0;
    }
    height_split result;
    if (above && below) {
        const auto cross = [&](const wide_point& a, const wide_point& b, const wide_rational&, const wide_rational&) {
            const auto t = math.divide(math.subtract(level, a.y), math.subtract(b.y, a.y));
            return wide_point{lerp(math, a.x, b.x, t), level, lerp(math, a.z, b.z, t)};
        };
        result.above = clip(polygon, [&](const wide_point& point) { return math.subtract(point.y, level); }, cross);
        result.at_or_below =
            clip(polygon, [&](const wide_point& point) { return math.subtract(level, point.y); }, cross);
    } else if (above) {
        result.above.emplace(polygon.begin(), polygon.end());
    } else {
        result.at_or_below.emplace(polygon.begin(), polygon.end());
    }
    if (auto& part = result.above; part)
        retain(storage, *part);
    if (auto& part = result.at_or_below; part)
        retain(storage, *part);
    return result;
}

} // namespace khaoz::worlddata::map::water_geometry
