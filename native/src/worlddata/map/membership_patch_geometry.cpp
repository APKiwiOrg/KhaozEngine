#include "membership_patch_geometry.hpp"

#include "worlddata/tiles/vector_math.hpp"

#include <cmath>

namespace khaoz::worlddata::map {
namespace {

std::size_t patch_index(const surface_patch_view& patch, patch_cell cell) noexcept {
    return static_cast<std::size_t>(cell.z) * static_cast<std::size_t>(patch.rectangle.width) +
           static_cast<std::size_t>(cell.x);
}

} // namespace

membership_patch_geometry::membership_patch_geometry(const fp::FpScope& scope, const validated_ground& patch,
                                                     submission_anchor anchor) noexcept
    : patch_(patch), builder_(scope, patch, anchor) {
    for (const auto& edge : patch.patch().edge_subdivisions)
        subdivisions_[4 * patch_index(patch.patch(), {edge.x, edge.z}) + edge.edge] =
            static_cast<std::uint8_t>(edge.segments);
}

membership_patch_geometry::membership_patch_geometry(const fp::FpScope& scope, const validated_ground& patch,
                                                     submission_anchor anchor,
                                                     std::span<const std::uint8_t> subdivisions) noexcept
    : patch_(patch), builder_(scope, patch, anchor), borrowed_subdivisions_(subdivisions) {}

bool membership_patch_geometry::point(patch_cell cell, lattice_point point, ground_vertex& into) const noexcept {
    const auto [a, b] = ends(point);
    const auto first = local_twice(a);
    if (a == b)
        return corner({cell.x + first.x / 2, cell.z + first.z / 2}, into);
    const auto second = local_twice(b);
    ground_vertex from, to;
    return corner({cell.x + first.x / 2, cell.z + first.z / 2}, from) &&
           corner({cell.x + second.x / 2, cell.z + second.z / 2}, to) && builder_.midpoint(cell, point, from, to, into);
}

bool membership_patch_geometry::topology(patch_cell cell, cell_triangles& triangles,
                                         std::size_t& count) const noexcept {
    const auto& row = patch().cells[patch_index(patch(), cell)];
    const auto split = split_sw_ne(heights_of(patch(), cell.x, cell.z), {row.cut, row.rotation, row.topology});
    const auto* diagonal = std::get_if<bool>(&split);
    if (diagonal == nullptr)
        return false;
    count = triangulate(row.overlay == 0 ? std::uint8_t{0} : row.cut, row.rotation, *diagonal, triangles);
    return true;
}

bool membership_patch_geometry::parents(patch_cell cell, std::span<membership_parent_vertices, max_cell_triangles> into,
                                        std::size_t& count) const noexcept {
    cell_triangles triangles;
    if (!topology(cell, triangles, count))
        return false;
    for (std::size_t i = 0; i < count; ++i) {
        auto& parent = into[i];
        parent.topology = triangles[i];
        if (!point(cell, parent.topology.a, parent.corners[0]) || !point(cell, parent.topology.b, parent.corners[1]) ||
            !point(cell, parent.topology.c, parent.corners[2]))
            return false;
    }
    return true;
}

std::int32_t membership_patch_geometry::segments(patch_cell cell, cell_edge edge) const noexcept {
    const auto offset = 4 * patch_index(patch(), cell) + static_cast<std::size_t>(edge);
    if (!borrowed_subdivisions_)
        return subdivisions_[offset];
    return borrowed_subdivisions_->empty() ? 0 : (*borrowed_subdivisions_)[offset];
}

bool membership_patch_geometry::boundary(patch_cell cell, const membership_parent_vertices& parent,
                                         std::span<ground_vertex, max_parent_children> into,
                                         std::size_t& count) const noexcept {
    const std::array points{parent.topology.a, parent.topology.b, parent.topology.c};
    count = 0;
    for (std::size_t i = 0; i < points.size(); ++i) {
        const auto j = (i + 1) % points.size();
        const auto& from = parent.corners[i];
        const auto& to = parent.corners[j];
        into[count++] = from;
        const auto run = edge_of(points[i], points[j]);
        if (!run)
            continue;
        const auto divisions = segments(cell, run->edge);
        for (std::int32_t i_step = 1; i_step < divisions; ++i_step) {
            const auto step = run->start < run->end ? i_step : divisions - i_step;
            if (between(step, divisions, *run) &&
                !builder_.insert({cell, *run, step, divisions}, from, to, into[count++]))
                return false;
        }
    }
    return true;
}

bool membership_patch_geometry::centre(patch_cell cell, const membership_parent_vertices& parent,
                                       ground_vertex& into) const noexcept {
    const auto& p = parent.corners;
    return builder_.centre(cell, parent.topology, {&p[0], &p[1], &p[2]}, into);
}

bool membership_patch_geometry::visit_addresses(
    patch_cell cell, const std::function<bool(const membership_lattice_vertex&)>& visit) const {
    const auto stored = [&](lattice_point point) -> std::optional<bool> {
        membership_lattice_vertex row{{}, point, point, {}};
        if (!builder_.point_address(cell, point, row.address))
            return std::nullopt;
        return visit(row);
    };
    for (const auto corner : {lattice_point::sw, lattice_point::se, lattice_point::nw, lattice_point::ne}) {
        const auto keep_going = stored(corner);
        if (!keep_going || !*keep_going)
            return keep_going.has_value();
    }
    if (!patch_present(patch(), cell))
        return true;

    cell_triangles triangles;
    std::size_t count = 0;
    if (!topology(cell, triangles, count))
        return false;
    for (const auto& parent : std::span(triangles).first(count)) {
        const std::array points{parent.a, parent.b, parent.c};
        for (std::size_t i = 0; i < points.size(); ++i) {
            const auto from = points[i];
            const auto to = points[(i + 1) % points.size()];
            const auto keep_going = stored(from);
            if (!keep_going || !*keep_going)
                return keep_going.has_value();
            const auto run = edge_of(from, to);
            if (!run)
                continue;
            const auto divisions = segments(cell, run->edge);
            for (std::int32_t step = 1; step < divisions; ++step) {
                if (!between(step, divisions, *run))
                    continue;
                membership_lattice_vertex row{{}, from, to, {cell, *run, step, divisions}};
                if (!builder_.insert_address(row.insertion, row.address))
                    return false;
                if (!visit(row))
                    return true;
            }
        }
    }
    return true;
}

bool membership_patch_geometry::lift(patch_cell cell, const membership_lattice_vertex& vertex,
                                     ground_vertex& into) const noexcept {
    if (vertex.insertion.segments == 0)
        return point(cell, vertex.from, into);
    ground_vertex from{}, to{};
    return point(cell, vertex.from, from) && point(cell, vertex.to, to) &&
           builder_.insert(vertex.insertion, from, to, into);
}

bool patch_has_cell(const surface_patch_view& patch, patch_cell cell) noexcept {
    return 0 <= cell.x && cell.x < patch.rectangle.width && 0 <= cell.z && cell.z < patch.rectangle.depth;
}

bool patch_present(const surface_patch_view& patch, patch_cell cell) noexcept {
    if (!patch_has_cell(patch, cell))
        return false;
    const auto index = patch_index(patch, cell);
    return (patch.presence[index / 64] & (std::uint64_t{1} << (index % 64))) != 0;
}

patch_cell patch_coordinates(const surface_patch_view& patch, std::int32_t slot) noexcept {
    return {slot % 64 - patch.rectangle.min_x, slot / 64 - patch.rectangle.min_z};
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
bool membership_normal(const fp::FpScope& scope, const ground_vertex& a, const ground_vertex& b, const ground_vertex& c,
                       bool upward) noexcept {
    const auto from_a = [&](const ground_vertex& vertex) {
        return float3{vertex.offset.x - a.offset.x, vertex.offset.y - a.offset.y, vertex.offset.z - a.offset.z};
    };
    const auto normal = tiles::normalize(scope, tiles::cross(scope, from_a(b), from_a(c)));
    return std::isfinite(normal.x) && std::isfinite(normal.y) && std::isfinite(normal.z) && (!upward || normal.y > 0);
}

} // namespace khaoz::worlddata::map
