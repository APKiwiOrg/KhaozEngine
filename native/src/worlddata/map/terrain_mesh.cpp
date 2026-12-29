#include "terrain_mesh.hpp"

#include "exact_affine.hpp"
#include "paint_clip.hpp"
#include "space_geometry.hpp"
#include "worlddata/tiles/vector_math.hpp"

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

constexpr double feather_width = .2;
using reason = refusal_reason;

double distance(const fp::FpScope& scope, paint::arithmetic& math, exact_point a, exact_point b) {
    const auto x = math.subtract(wide_rational::from(b.x), wide_rational::from(a.x)).to_double(scope);
    const auto z = math.subtract(wide_rational::from(b.z), wide_rational::from(a.z)).to_double(scope);
    return std::sqrt(x * x + z * z);
}

std::uint32_t divisions(const fp::FpScope& scope, paint::arithmetic& math, const surface_triangle& triangle,
                        bool feather) {
    if (!feather)
        return 1;
    const auto& [a, b, c] = triangle;
    const auto extent =
        std::max(distance(scope, math, a, b), std::max(distance(scope, math, a, c), distance(scope, math, b, c)));
    std::uint32_t count = 1;
    while (count * feather_width < extent * 2) {
        if (count > std::numeric_limits<std::int32_t>::max() / 2U)
            reject(refusal(reason::work_capacity_exceeded).operation("Terrain.Subdivide"));
        count *= 2;
    }
    return count;
}

template <typename Visit>
void visit_fan(const fp::FpScope& scope, std::span<const terrain_mesh_input> inputs, std::pmr::memory_resource& memory,
               Visit visit) {
    for (const auto& input : inputs) {
        if (terrain_base_material(input.partition.paint) == 0)
            continue;
        const auto points = input.partition.polygon;
        const bool feather = terrain_needs_feather(input.partition.paint);
        for (std::size_t i = 1; i + 1 < points.size(); ++i) {
            const surface_triangle triangle{points.front(), points[i], points[i + 1]};
            if (input.face->role != terrain_face_role::wall &&
                exact_affine::orientation(scope, horizontal(triangle[0]), horizontal(triangle[1]),
                                          horizontal(triangle[2]))
                        .sign == 0)
                continue;
            paint::arithmetic math(memory);
            visit(input, triangle, divisions(scope, math, triangle, feather));
        }
    }
}

wide_point interpolate(paint::arithmetic& math, const surface_triangle& triangle, std::uint32_t x, std::uint32_t y,
                       std::uint32_t width) {
    exact_value ratio_x, ratio_y;
    require(exact_value::make(x, width, ratio_x));
    require(exact_value::make(y, width, ratio_y));
    const auto wb = wide_rational::from(ratio_x), wc = wide_rational::from(ratio_y);
    const auto& [a, b, c] = triangle;
    const auto interpolate_axis = [&](exact_value p, exact_value q, exact_value r) {
        const auto first = wide_rational::from(p);
        return math.add(math.add(first, math.multiply(math.subtract(wide_rational::from(q), first), wb)),
                        math.multiply(math.subtract(wide_rational::from(r), first), wc));
    };
    return {interpolate_axis(a.x, b.x, c.x), interpolate_axis(a.y, b.y, c.y), interpolate_axis(a.z, b.z, c.z)};
}

float local(paint::arithmetic& math, const wide_rational& axis, std::int64_t anchor) {
    exact_value offset;
    require(math.subtract(axis, wide_rational::from(anchor)).try_narrow(offset));
    return offset.to_single();
}

double edge_distance(const fp::FpScope& scope, paint::arithmetic& math, const wide_xz& point,
                     const terrain_outline_edge& edge) {
    const auto a = wide_xz::from(edge.a), b = wide_xz::from(edge.b);
    const auto dx = math.subtract(b.x, a.x).to_double(scope), dz = math.subtract(b.z, a.z).to_double(scope);
    const auto x = math.subtract(point.x, a.x).to_double(scope), z = math.subtract(point.z, a.z).to_double(scope);
    const auto ratio = (x * dx + z * dz) / (dx * dx + dz * dz);
    if (std::isnan(ratio))
        return ratio;
    const auto t = std::clamp(ratio, 0.0, 1.0);
    const auto rx = x - t * dx, rz = z - t * dz;
    return std::sqrt(rx * rx + rz * rz);
}

float blend(const fp::FpScope& scope, const wide_xz& point, std::span<const terrain_outline_edge> edges,
            const terrain_feather_index* index, std::pmr::memory_resource& memory) {
    double from_edge = std::numeric_limits<double>::infinity();
    const auto probe = [&](const terrain_outline_edge& edge) {
        if (std::isnan(from_edge))
            return;
        paint::arithmetic math(memory);
        const auto distance = edge_distance(scope, math, point, edge);
        from_edge = std::isnan(distance) ? distance : std::min(from_edge, distance);
    };
    const auto candidates = index == nullptr ? std::nullopt : index->candidates(scope, point);
    if (candidates)
        for (const auto candidate : *candidates)
            probe(edges[candidate.edge]);
    else
        for (const auto& edge : edges)
            probe(edge);
    if (std::isnan(from_edge))
        return static_cast<float>(from_edge);
    const auto weight = std::clamp(from_edge / feather_width, 0.0, 1.0);
    return static_cast<float>(weight * weight * (3 - 2 * weight));
}

float3 difference(float3 a, float3 b) noexcept { return {a.x - b.x, a.y - b.y, a.z - b.z}; }

void emit(const fp::FpScope& scope, terrain_mesh_rows& rows, terrain_triangle_row face, terrain_vertex a,
          terrain_vertex b, terrain_vertex c) {
    const auto cross = tiles::cross(scope, difference(b.position, a.position), difference(c.position, a.position));
    const auto squared = tiles::dot(scope, cross, cross);
    if (squared == 0)
        reject(refusal(reason::geometry_not_representable)
                   .operation("Terrain.Subdivide")
                   .field_path("Triangle")
                   .actual_number(squared));
    if (tiles::dot(scope, cross, a.normal) < 0)
        std::swap(b, c);
    for (const auto vertex : {a, b, c}) {
        rows.indices.push_back(static_cast<std::uint32_t>(rows.vertices.size()));
        rows.vertices.push_back(vertex);
    }
    rows.triangles.push_back(face);
}

} // namespace

std::uint16_t terrain_base_material(paint_coverage paint) noexcept {
    return paint.overlay_covers && paint.overlay != 0 && !terrain_needs_feather(paint) ? paint.overlay : paint.underlay;
}

std::uint64_t admit_terrain_mesh(const fp::FpScope& scope, std::span<const terrain_mesh_input> inputs,
                                 terrain_admission& admission, std::pmr::memory_resource& memory) {
    std::uint64_t count = 0;
    visit_fan(scope, inputs, memory, [&](const auto&, const auto&, std::uint64_t width) {
        const auto before = admission.bytes();
        admission.compilation(width * width);
        admission.complete(before, 0);
        count += width * width;
    });
    return count;
}

std::uint64_t count_terrain_triangles(const fp::FpScope& scope, std::span<const terrain_mesh_input> inputs,
                                      std::pmr::memory_resource& memory) {
    std::uint64_t count = 0;
    visit_fan(scope, inputs, memory, [&](const auto&, const auto&, std::uint64_t width) {
        const auto faces = width * width;
        if (faces > std::numeric_limits<std::uint64_t>::max() - count)
            throw not_exact(exact_status::overflow);
        count += faces;
    });
    return count;
}

terrain_mesh_rows build_terrain_mesh(const fp::FpScope& scope, std::span<const terrain_mesh_input> inputs,
                                     submission_anchor anchor, const terrain_outlines& outlines,
                                     std::span<const std::optional<terrain_feather_index>> indices,
                                     std::uint64_t triangles, std::pmr::memory_resource& memory) {
    if (triangles > std::numeric_limits<std::uint32_t>::max() / 3U)
        reject(refusal(reason::work_capacity_exceeded).operation("Terrain.Subdivide"));
    terrain_mesh_rows rows{std::pmr::vector<terrain_vertex>(&memory), std::pmr::vector<std::uint32_t>(&memory),
                           std::pmr::vector<terrain_triangle_row>(&memory)};
    rows.vertices.reserve(static_cast<std::size_t>(triangles * 3U));
    rows.indices.reserve(static_cast<std::size_t>(triangles * 3U));
    rows.triangles.reserve(static_cast<std::size_t>(triangles));
    visit_fan(scope, inputs, memory, [&](const auto& input, const auto& triangle, std::uint32_t width) {
        const auto paint = input.partition.paint;
        const bool feather = terrain_needs_feather(paint);
        std::span<const terrain_outline_edge> edges;
        const terrain_feather_index* index = nullptr;
        if (feather) {
            const auto key = terrain_feather_key(input.partition);
            const auto outline = outlines.find(key);
            if (!outline)
                reject(refusal(reason::surface_paint_boundary_invalid).operation("Terrain.Feather"));
            edges = outlines.edges[*outline];
            if (*outline < indices.size() && indices[*outline])
                index = &*indices[*outline];
        }
        const terrain_triangle_row face{input.face->key, terrain_base_material(paint),
                                        feather ? paint.overlay : std::uint16_t{0}};
        const auto stride = static_cast<std::size_t>(width) + 1;
        std::pmr::vector<terrain_vertex> grid(stride * stride, &memory);
        for (std::uint32_t y = 0; y <= width; ++y)
            for (std::uint32_t x = 0; x <= width - y; ++x) {
                paint::arithmetic math(memory);
                const auto point = interpolate(math, triangle, x, y, width);
                const auto weight = feather ? blend(scope, point.xz(), edges, index, memory) : 0.0F;
                const auto position = float3{local(math, point.x, anchor.x), local(math, point.y, anchor.y),
                                             local(math, point.z, anchor.z)};
                grid[y * stride + x] = {position, input.face->normal, weight};
            }
        for (std::uint32_t y = 0; y < width; ++y)
            for (std::uint32_t x = 0; x < width - y; ++x) {
                const auto at = y * stride + x, next = at + stride;
                emit(scope, rows, face, grid[at], grid[at + 1], grid[next]);
                if (x + y < width - 1)
                    emit(scope, rows, face, grid[at + 1], grid[next + 1], grid[next]);
            }
    });
    return rows;
}

} // namespace khaoz::worlddata::map
