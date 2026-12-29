#include "water_refinement.hpp"

#include "map_text.hpp"
#include "paint_clip.hpp"

#include <algorithm>
#include <array>
#include <memory_resource>
#include <set>
#include <tuple>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

struct face_ref {
    const water_bound_face* source;
    std::size_t ordinal;
};

bool before(face_ref a, face_ref b) {
    const auto& left = a.source->key;
    const auto& right = b.source->key;
    if (const auto order = ordinal_compare(left.owner, right.owner); order != 0)
        return order < 0;
    if (const auto order = key_compare(left.patch, right.patch); order != 0)
        return order < 0;
    return std::tie(left.cell, left.parent, left.child, left.side, a.ordinal) <
           std::tie(right.cell, right.parent, right.child, right.side, b.ordinal);
}

water_refinement_failure capacity(std::string_view name, std::int64_t count, std::int64_t limit,
                                  std::string_view field = {}) {
    space_refusal error(refusal_reason::work_capacity_exceeded);
    error.detail.budget(name).actual_count(count).limit(limit);
    if (!field.empty())
        error.detail.field_path(field);
    return {space_refinement_status::capacity_exceeded, std::move(error)};
}

wide_rational height(paint::arithmetic& math, const surface_triangle& face, const wide_xz& point) {
    const auto a = wide_point::from(face[0]);
    const auto b = wide_point::from(face[1]);
    const auto c = wide_point::from(face[2]);
    const auto area = math.cross(a.xz(), b.xz(), c.xz());
    return math.add(
        math.add(a.y, math.multiply(math.subtract(b.y, a.y), math.divide(math.cross(a.xz(), point, c.xz()), area))),
        math.multiply(math.subtract(c.y, a.y), math.divide(math.cross(a.xz(), b.xz(), point), area)));
}

struct clipped_face {
    const water_bound_face* face;
    paint::polygon polygon;
    paint::bounds extent;
};

std::vector<clipped_face> clip_faces(paint::arithmetic& math, std::span<const water_bound_face> faces,
                                     std::span<const wide_xz> boundary, std::pmr::memory_resource& memory) {
    std::vector<face_ref> ordered;
    ordered.reserve(faces.size());
    for (std::size_t i = 0; i < faces.size(); ++i)
        ordered.push_back({&faces[i], i});
    std::ranges::sort(ordered, before);
    std::vector<clipped_face> result;
    for (const auto& [face, rank] : ordered) {
        const auto& triangle = face->vertices;
        std::array points{wide_point::from(triangle[0]).xz(), wide_point::from(triangle[1]).xz(),
                          wide_point::from(triangle[2]).xz()};
        const auto sign = paint::area_sign(math, points);
        if (sign == 0) {
            auto error = refusal(refusal_reason::geometry_not_representable).patch(face->key.patch);
            error.surface_id(face->key.patch.surface_id).slot_cell(face->key.cell).operation("RefinePolygonWide");
            reject(error);
        }
        if (sign < 0)
            std::ranges::reverse(points);
        auto clipped = paint::intersect(math, {points, boundary}, memory);
        if (paint::area_sign(math, clipped) > 0) {
            const auto bounds = paint::polygon_bounds(math, clipped);
            result.push_back({face, std::move(clipped), bounds});
        }
    }
    return result;
}

wide_rational sum(paint::arithmetic& math, water_exact_storage& temporary, std::span<const clipped_face> faces) {
    wide_rational total;
    for (const auto& face : faces)
        total = math.add(total, water_geometry::signed_area(temporary, face.polygon));
    return total;
}

} // namespace

wide_rational water_wide_height(water_exact_storage& storage, const surface_triangle& face, const wide_xz& point) {
    paint::arithmetic math(*std::pmr::new_delete_resource());
    return storage.keep(height(math, face, point));
}

static water_refinement_result refine(water_exact_storage& retained, water_refinement_source source,
                                      const space_refinement_limits& limits, water_pair_budget& pairs) {
    const auto lower_count = static_cast<std::int64_t>(source.lower.size());
    const auto upper_count = source.upper ? static_cast<std::int64_t>(source.upper->size()) : 0;
    if (lower_count > limits.source_faces_per_bound)
        return capacity("MaxSourceFacesPerBound", lower_count, limits.source_faces_per_bound, "lower");
    if (upper_count > limits.source_faces_per_bound)
        return capacity("MaxSourceFacesPerBound", upper_count, limits.source_faces_per_bound, "upper");

    auto& memory = *std::pmr::new_delete_resource();
    paint::arithmetic math(memory);
    water_exact_storage scratch(memory);
    auto cell_area = water_geometry::signed_area(scratch, source.boundary);
    if (cell_area.sign() == 0) {
        space_refusal error(refusal_reason::bounds_invalid);
        error.detail.field_path("boundary");
        return water_refinement_failure(space_refinement_status::invalid, std::move(error));
    }
    paint::polygon boundary(source.boundary.begin(), source.boundary.end(), &memory);
    if (cell_area.sign() < 0) {
        std::ranges::reverse(boundary);
        cell_area = cell_area.negate();
    }

    pairs.charge(static_cast<std::uint64_t>(lower_count + upper_count));
    const auto bottom = clip_faces(math, source.lower, boundary, memory);
    const auto upper = source.upper;
    const auto top = upper ? clip_faces(math, *upper, boundary, memory) : std::vector<clipped_face>{};
    const auto count = static_cast<std::int64_t>(bottom.size()) * static_cast<std::int64_t>(top.size());
    pairs.charge(static_cast<std::uint64_t>(count));
    if (count > limits.pair_checks)
        return capacity("MaxPairChecks", count, limits.pair_checks);

    water_refined_area result{};
    const auto less = [&](const wide_xz& a, const wide_xz& b) { return math.compare(a, b) < 0; };
    std::set<wide_xz, decltype(less)> vertices(less);
    std::optional<wide_rational> separation;
    const auto emit = [&](const water_bound_face* lo, const water_bound_face* hi,
                          paint::polygon polygon) -> std::optional<water_refinement_failure> {
        const auto next_face = static_cast<std::int64_t>(result.faces.size()) + 1;
        if (next_face > limits.faces)
            return capacity("MaxRefinementFaces", next_face, limits.faces);
        for (const auto& point : polygon) {
            if (!vertices.contains(point) && static_cast<std::int64_t>(vertices.size()) >= limits.vertices)
                return capacity("MaxRefinementVertices", static_cast<std::int64_t>(vertices.size()) + 1,
                                limits.vertices);
            vertices.insert(point);
            if (hi != nullptr) {
                const auto delta = math.subtract(height(math, hi->vertices, point), height(math, lo->vertices, point));
                if (!separation || math.compare(delta, *separation) < 0)
                    separation = delta;
            }
        }
        paint::normalize(math, polygon);
        result.faces.push_back({lo, hi, {polygon.begin(), polygon.end()}});
        return std::nullopt;
    };

    for (const auto& lo : bottom) {
        if (!upper) {
            if (auto failure = emit(lo.face, nullptr, paint::polygon(lo.polygon, &memory)))
                return std::move(*failure);
            continue;
        }
        for (const auto& hi : top) {
            if (!paint::overlaps(math, lo.extent, hi.extent))
                continue;
            auto intersection = paint::intersect(math, {lo.polygon, hi.polygon}, memory);
            if (paint::area_sign(math, intersection) != 0)
                if (auto failure = emit(lo.face, hi.face, std::move(intersection)))
                    return std::move(*failure);
        }
    }
    for (auto& face : result.faces)
        for (auto& point : face.polygon)
            point = retained.keep(point);
    result.cell_area = retained.keep(cell_area);
    result.lower_area = retained.keep(sum(math, scratch, bottom));
    if (upper)
        result.upper_area = retained.keep(sum(math, scratch, top));
    if (separation)
        result.separation = retained.keep(*separation);
    return result;
}

water_refinement_result refine_water_cell(water_exact_storage& retained, water_refinement_source source,
                                          const space_refinement_limits& limits, water_pair_budget& pairs) {
    try {
        return refine(retained, source, limits, pairs);
    } catch (const water_work_refusal& failure) {
        if (failure.capacity_requested)
            throw;
        space_refusal result(failure.finding.reason);
        result.detail = failure.finding;
        return water_refinement_failure(space_refinement_status::invalid, std::move(result));
    } catch (const refusal_error& failure) {
        space_refusal result(failure.detail.reason);
        result.detail = failure.detail;
        return water_refinement_failure(space_refinement_status::invalid, std::move(result));
    } catch (const paint::precision_error&) {
        space_refusal result(refusal_reason::geometry_not_representable);
        result.detail.operation("RefinePolygonWide");
        return water_refinement_failure(space_refinement_status::not_representable, std::move(result));
    }
}

} // namespace khaoz::worlddata::map
