#include "prism_coverage_refinement.hpp"

#include "paint_work.hpp"

#include <array>
#include <set>

namespace khaoz::worlddata::map::prism_coverage {
namespace {

struct bound_piece {
    const surface_triangle* triangle;
    polygon points;
    bounds extent;
};

struct clipped_bound {
    std::vector<bound_piece> pieces;
    wide_rational area;
};

clipped_bound clip_bound(arithmetic& math, std::span<const surface_triangle> faces, polygon_view cell,
                         std::pmr::memory_resource& scratch) {
    clipped_bound result;
    for (const auto& face : faces) {
        std::pmr::monotonic_buffer_resource temporary;
        arithmetic clipping(temporary);
        std::array triangle{wide_point::from(face[0]).xz(), wide_point::from(face[1]).xz(),
                            wide_point::from(face[2]).xz()};
        const auto orientation = paint::area_sign(clipping, triangle);
        if (orientation == 0)
            throw paint::precision_error{};
        if (orientation < 0)
            std::swap(triangle[0], triangle[2]);
        const auto inside = paint::intersect(clipping, {triangle, cell}, temporary);
        const auto area = twice_area(clipping, inside);
        if (area.sign() <= 0)
            continue;
        result.area = math.add(result.area, area);
        auto saved = copy_polygon(inside, scratch);
        const auto extent = paint::polygon_bounds(math, saved);
        result.pieces.push_back({&face, std::move(saved), extent});
    }
    return result;
}

} // namespace

refined_footprint refine(arithmetic& math, const refinement_input& input, const space_refinement_limits& limits,
                         std::pmr::memory_resource& scratch) {
    auto cell = polygon(&scratch);
    for (const auto& point : input.cell)
        cell.push_back(wide_xz::from(point));
    paint::normalize(math, cell);
    const auto area = twice_area(math, cell);
    if (area.sign() == 0)
        reject(refusal(refusal_reason::bounds_invalid).field_path("boundary"));
    const auto lower = clip_bound(math, input.lower, cell, scratch);
    const auto upper = input.upper ? clip_bound(math, *input.upper, cell, scratch) : clipped_bound{};
    const auto pairs = static_cast<std::int64_t>(lower.pieces.size()) * static_cast<std::int64_t>(upper.pieces.size());
    paint::require_count(pairs, limits.pair_checks, "MaxPairChecks");
    auto result = refined_footprint{{}, lower.area == area, !input.upper || upper.area == area};
    auto before = [&](const wide_xz& a, const wide_xz& b) { return math.compare(a, b) < 0; };
    std::pmr::set<wide_xz, decltype(before)> vertices(before, &scratch);
    const auto emit = [&](polygon points, const surface_triangle& floor, const surface_triangle* ceiling) {
        paint::require_count(static_cast<std::int64_t>(result.pieces.size()) + 1, limits.faces, "MaxRefinementFaces");
        for (const auto& point : points)
            if (!vertices.contains(point)) {
                paint::require_count(static_cast<std::int64_t>(vertices.size()) + 1, limits.vertices,
                                     "MaxRefinementVertices");
                vertices.insert(point);
            }
        paint::normalize(math, points);
        result.pieces.push_back(
            {std::move(points), {floor, ceiling == nullptr ? std::nullopt : std::optional<height>(*ceiling)}});
    };
    for (const auto& bottom : lower.pieces) {
        if (!input.upper) {
            emit(polygon(bottom.points, &scratch), *bottom.triangle, nullptr);
            continue;
        }
        for (const auto& top : upper.pieces) {
            if (!paint::overlaps(math, bottom.extent, top.extent))
                continue;
            std::pmr::monotonic_buffer_resource temporary;
            arithmetic clipping(temporary);
            const auto clipped = paint::intersect(clipping, {bottom.points, top.points}, temporary);
            if (paint::area_sign(clipping, clipped) != 0)
                emit(copy_polygon(clipped, scratch), *bottom.triangle, top.triangle);
        }
    }
    return result;
}

} // namespace khaoz::worlddata::map::prism_coverage
