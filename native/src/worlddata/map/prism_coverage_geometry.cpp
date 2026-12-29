#include "prism_coverage_geometry.hpp"

#include <algorithm>
#include <array>
#include <numeric>

namespace khaoz::worlddata::map::prism_coverage {
namespace {

wide_rational keep(const wide_rational& value, std::pmr::memory_resource& storage,
                   std::pmr::vector<std::uint64_t>& scratch) {
    const auto parts = value.parts();
    const auto width = std::max(parts.numerator.size(), parts.denominator.size());
    if (width <= 1)
        return value;
    const auto count = parts.numerator.size() + parts.denominator.size();
    auto* saved = std::pmr::polymorphic_allocator<std::uint64_t>(&storage).allocate(count);
    scratch.resize(wide_rational_storage::scratch_limbs(width));
    wide_rational result;
    if (wide_rational::make(parts, {{saved, count}, scratch}, result) != exact_status::ok)
        throw paint::precision_error{};
    return result;
}

void include(arithmetic& math, bounds& extent, const bounds& candidate) {
    if (math.compare(candidate.minimum.x, extent.minimum.x) < 0)
        extent.minimum.x = candidate.minimum.x;
    if (math.compare(candidate.minimum.z, extent.minimum.z) < 0)
        extent.minimum.z = candidate.minimum.z;
    if (math.compare(candidate.maximum.x, extent.maximum.x) > 0)
        extent.maximum.x = candidate.maximum.x;
    if (math.compare(candidate.maximum.z, extent.maximum.z) > 0)
        extent.maximum.z = candidate.maximum.z;
}

} // namespace

wide_rational at(arithmetic& math, const height& plane, wide_xz point) {
    if (const auto* fixed = std::get_if<exact_value>(&plane))
        return wide_rational::from(*fixed);
    const auto& triangle = std::get<surface_triangle>(plane);
    const auto a = wide_point::from(triangle[0]);
    const auto b = wide_point::from(triangle[1]);
    const auto c = wide_point::from(triangle[2]);
    const auto area = math.cross(a.xz(), b.xz(), c.xz());
    const auto along_b = math.divide(math.cross(a.xz(), point, c.xz()), area);
    const auto along_c = math.divide(math.cross(a.xz(), b.xz(), point), area);
    return math.add(math.add(a.y, math.multiply(math.subtract(b.y, a.y), along_b)),
                    math.multiply(math.subtract(c.y, a.y), along_c));
}

wide_rational twice_area(arithmetic& math, polygon_view points) {
    wide_rational area;
    for (std::size_t i = 1; i + 1 < points.size(); ++i)
        area = math.add(area, math.cross(points.front(), points[i], points[i + 1]));
    return area;
}

polygon copy_polygon(polygon_view points, std::pmr::memory_resource& storage) {
    polygon result(&storage);
    result.reserve(points.size());
    std::pmr::vector<std::uint64_t> scratch;
    for (const auto& point : points)
        result.push_back({keep(point.x, storage, scratch), keep(point.z, storage, scratch)});
    return result;
}

polygon clip_height(arithmetic& math, polygon_view points, height_test test, std::pmr::memory_resource& storage) {
    polygon result(&storage);
    if (points.empty())
        return result;
    auto from = points.back();
    auto previous = math.subtract(at(math, test.above, from), at(math, test.below, from));
    for (const auto& to : points) {
        auto next = math.subtract(at(math, test.above, to), at(math, test.below, to));
        if ((previous.sign() < 0) != (next.sign() < 0)) {
            const auto fraction = math.divide(previous, math.subtract(previous, next));
            result.push_back({math.add(from.x, math.multiply(math.subtract(to.x, from.x), fraction)),
                              math.add(from.z, math.multiply(math.subtract(to.z, from.z), fraction))});
        }
        if (next.sign() >= 0)
            result.push_back(to);
        from = to;
        previous = next;
    }
    paint::distinct(math, result);
    return result;
}

bool strictly_above(arithmetic& math, polygon_view points, height_test test) {
    return std::ranges::any_of(points, [&](const wide_xz& point) {
        return math.compare(at(math, test.above, point), at(math, test.below, point)) > 0;
    });
}

void subtract(arithmetic& math, polygon_difference input, std::pmr::vector<polygon>& out,
              std::pmr::memory_resource& storage) {
    polygon remaining(input.subject.begin(), input.subject.end(), &storage);
    for (std::size_t i = 0; i < input.cutter.size() && !remaining.empty(); ++i) {
        const auto a = input.cutter[i], b = input.cutter[(i + 1) % input.cutter.size()];
        auto outside = paint::half_plane(math, remaining, a, b, -1, storage);
        if (paint::area_sign(math, outside) != 0)
            out.push_back(std::move(outside));
        remaining = paint::half_plane(math, remaining, a, b, 1, storage);
    }
}

bounds_index::bounds_index(arithmetic& math, std::span<const bounds> boxes) : boxes_(boxes), order_(boxes.size()) {
    std::iota(order_.begin(), order_.end(), std::size_t{0});
    if (!boxes.empty())
        build(math, 0, boxes.size(), true);
}

void bounds_index::build(arithmetic& math, std::size_t first, std::size_t last, bool split_x) {
    auto extent = boxes_[order_[first]];
    for (std::size_t i = first + 1; i < last; ++i)
        include(math, extent, boxes_[order_[i]]);
    const auto index = nodes_.size();
    nodes_.push_back({extent, first, last});
    if (last - first <= 8)
        return;
    auto rows = std::span(order_).subspan(first, last - first);
    std::ranges::sort(rows, [&](std::size_t a, std::size_t b) {
        const auto& p = boxes_[a].minimum;
        const auto& q = boxes_[b].minimum;
        const auto order = split_x ? math.compare(p.x, q.x) : math.compare(p.z, q.z);
        return order == 0 ? a < b : order < 0;
    });
    const auto middle = first + (last - first) / 2;
    build(math, first, middle, !split_x);
    nodes_[index].right = nodes_.size();
    build(math, middle, last, !split_x);
}

bool is_rectangle(polygon_view points, const bounds& extent) {
    return points.size() == 4 && std::ranges::all_of(points, [&](const auto& corner) {
               return (corner.x == extent.minimum.x || corner.x == extent.maximum.x) &&
                      (corner.z == extent.minimum.z || corner.z == extent.maximum.z);
           });
}

std::optional<exact_value> covered_floor(arithmetic& math, const bounds& room, const occupied_piece& parent) {
    if (!parent.canonical_floor || parent.vertical.upper)
        return std::nullopt;
    const auto* triangle = std::get_if<surface_triangle>(&parent.vertical.lower);
    if (triangle == nullptr || (*triangle)[0].y != (*triangle)[1].y || (*triangle)[0].y != (*triangle)[2].y)
        return std::nullopt;
    const auto& extent = parent.extent;
    if (math.compare(room.minimum.x, extent.minimum.x) > 0 || math.compare(room.maximum.x, extent.maximum.x) < 0 ||
        math.compare(room.minimum.z, extent.minimum.z) > 0 || math.compare(room.maximum.z, extent.maximum.z) < 0)
        return std::nullopt;
    return (*triangle)[0].y;
}

polygon intersect(arithmetic& math, paint::intersection input, std::pmr::memory_resource& storage,
                  occupied_clip_work* work) {
    if (!work || !occupied_clip_work::tracks(std::max(input.source.size(), input.clip.size())))
        return paint::intersect(math, input, storage);

    struct stage {
        std::pmr::monotonic_buffer_resource memory;
        arithmetic operations{memory};
        polygon points{&memory};
    };

    std::array<std::optional<stage>, 2> stages;
    auto current = input.source;
    for (std::size_t i = 0; i < input.clip.size() && !current.empty(); ++i) {
        work->half_plane(current.size());
        auto& next = stages[i % 2].emplace();
        next.points = paint::half_plane(next.operations, current, input.clip[i],
                                        input.clip[(i + 1) % input.clip.size()], 1, next.memory, true);
        current = next.points;
        stages[(i + 1) % 2].reset();
    }
    return copy_polygon(current, storage);
}

bool overlaps_height(const occupied_piece& a, const occupied_piece& b, occupied_clip_work* work) {
    std::pmr::monotonic_buffer_resource scratch;
    arithmetic math(scratch);
    auto overlap = prism_coverage::intersect(math, {a.points, b.points}, scratch, work);
    if (paint::area_sign(math, overlap) == 0)
        return false;
    if (a.vertical.upper)
        overlap = clip_height(math, overlap, {*a.vertical.upper, b.vertical.lower}, scratch);
    if (b.vertical.upper)
        overlap = clip_height(math, overlap, {*b.vertical.upper, a.vertical.lower}, scratch);
    return paint::area_sign(math, overlap) != 0 &&
           (!a.vertical.upper || strictly_above(math, overlap, {*a.vertical.upper, b.vertical.lower})) &&
           (!b.vertical.upper || strictly_above(math, overlap, {*b.vertical.upper, a.vertical.lower}));
}

} // namespace khaoz::worlddata::map::prism_coverage
