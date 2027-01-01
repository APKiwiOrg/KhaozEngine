#include "map_window_oracle_paint_cut.hpp"

#include "worlddata/map/paint_clip.hpp"
#include "worlddata/map/water_polygon.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <cstdint>
#include <iomanip>
#include <limits>
#include <memory_resource>
#include <span>
#include <sstream>
#include <tuple>
#include <utility>
#include <vector>

namespace map_window_oracle {
namespace {

using namespace khaoz::worlddata::map;

struct cut_vertex {
    wide_xz point;
    wide_rational y;
    wide_rational blend;
    wide_rational step_x;
    wide_rational step_z;
    wide_rational step_y;
};

struct cut_face {
    terrain_face_key key;
    std::uint16_t material;
    std::uint16_t overlay;
    std::array<cut_vertex, 3> corners;
    paint::polygon polygon;
    paint::bounds box;
    float3 normal;
    wide_rational height_limit;
    bool rounding;
    double cell_metres{};
    double slope{};
};

wide_rational absolute(paint::arithmetic& math, const wide_rational& value) {
    return value.sign() < 0 ? math.subtract(wide_rational{}, value) : value;
}

double half_step(float value) {
    constexpr auto infinity = std::numeric_limits<float>::infinity();
    return std::max(static_cast<double>(std::nextafter(value, infinity)) - value,
                    static_cast<double>(value) - std::nextafter(value, -infinity)) /
           2;
}

// Each local coordinate is rounded once. The vertical error includes the slope times both horizontal errors.
wide_rational height_limit(paint::arithmetic& math, const terrain_canonical_face& source, cut_face& row) {
    const auto& triangle = source.triangle;
    const auto delta = [&](auto coordinate, std::size_t point) {
        return math.subtract(wide_rational::from(triangle[point].*coordinate),
                             wide_rational::from(triangle[0].*coordinate));
    };
    const auto dx1 = delta(&exact_point::x, 1), dx2 = delta(&exact_point::x, 2);
    const auto dy1 = delta(&exact_point::y, 1), dy2 = delta(&exact_point::y, 2);
    const auto dz1 = delta(&exact_point::z, 1), dz2 = delta(&exact_point::z, 2);
    const auto determinant = math.subtract(math.multiply(dx1, dz2), math.multiply(dx2, dz1));
    const auto slope_x =
        absolute(math, math.divide(math.subtract(math.multiply(dy1, dz2), math.multiply(dy2, dz1)), determinant));
    const auto slope_z =
        absolute(math, math.divide(math.subtract(math.multiply(dx1, dy2), math.multiply(dx2, dy1)), determinant));
    const khaoz::fp::FpScope fp;
    row.slope = std::hypot(slope_x.to_double(fp), slope_z.to_double(fp));
    wide_rational largest;
    for (const auto& corner : row.corners) {
        const auto limit = math.add(
            corner.step_y, math.add(math.multiply(corner.step_x, slope_x), math.multiply(corner.step_z, slope_z)));
        if (math.compare(limit, largest) > 0)
            largest = limit;
    }
    return largest;
}

class cut_mesh {
  public:
    cut_mesh(rendered_window model, const space_scope& window, std::span<const terrain_face_key> affected,
             water_exact_storage& storage, paint::arithmetic& math) {
        const double x = window.frame.x * 128.0;
        const double z = window.frame.z * 128.0;
        const water_geometry::bounds box{
            {storage.from_double(x + window.minimum.x), storage.from_double(z + window.minimum.z)},
            {storage.from_double(x + window.maximum.x), storage.from_double(z + window.maximum.z)}};
        for (const auto& part : model.mesh.parts) {
            if (!part.sheet.patch || part.bounds[3] < x + window.minimum.x || part.bounds[0] > x + window.maximum.x ||
                part.bounds[5] < z + window.minimum.z || part.bounds[2] > z + window.maximum.z)
                continue;
            for (std::size_t index = part.face_first; index < part.face_first + part.face_count; ++index) {
                const auto& mesh = model.mesh.mesh;
                const auto& face = mesh.triangles[index];
                std::array<wide_xz, 3> ring;
                cut_face cut{face.face, face.underlay, face.overlay, {}, {}, {}, {}, {}, false};
                for (std::size_t i = 0; i < ring.size(); ++i) {
                    const auto& vertex = mesh.vertices[part.vertex_first + mesh.indices[3 * index + i]];
                    ring[i] = {math.add(wide_rational::from(part.anchor.x), storage.from_double(vertex.position.x)),
                               math.add(wide_rational::from(part.anchor.z), storage.from_double(vertex.position.z))};
                    cut.corners[i] = {
                        ring[i],
                        math.add(wide_rational::from(part.anchor.y), storage.from_double(vertex.position.y)),
                        storage.from_double(vertex.blend),
                        storage.from_double(half_step(vertex.position.x)),
                        storage.from_double(half_step(vertex.position.z)),
                        storage.from_double(half_step(vertex.position.y))};
                    cut.normal = vertex.normal;
                }
                const auto clipped = water_geometry::clip_to_rect(storage, ring, box);
                if (clipped.empty())
                    continue;
                cut.polygon.assign(clipped.begin(), clipped.end());
                paint::normalize(math, cut.polygon);
                if (cut.polygon.size() < 3)
                    continue;
                cut.box = paint::polygon_bounds(math, cut.polygon);
                const auto source = std::ranges::lower_bound(model.input.canonical.rows, face.face, {},
                                                             [](const auto* row) { return row->key; });
                cut.rounding = face.overlay == 0 && std::ranges::binary_search(affected, face.face) &&
                               source != model.input.canonical.rows.end() && (*source)->key == face.face &&
                               (*source)->role == terrain_face_role::floor;
                if (cut.rounding) {
                    cut.height_limit = height_limit(math, **source, cut);
                    if (const auto* surface = model.input.acquired.surface(cut.key.owner)) {
                        const auto cell = surface->ground.frame.lattice.cell_unit_metres;
                        const double scale = surface->pose ? surface->pose->scale : 1.0;
                        cut.cell_metres = scale * cell.numerator / cell.denominator;
                    }
                }
                faces.push_back(std::move(cut));
            }
        }
    }

    std::vector<cut_face> faces;
};

std::array<wide_rational, 2> at_corner(paint::arithmetic& math, const cut_face& face, wide_xz point) {
    const auto& row = face.corners;
    const auto determinant = math.cross(row[0].point, row[1].point, row[2].point);
    std::array<wide_rational, 2> values{};
    for (std::size_t at = 0; at < row.size(); ++at) {
        const auto weight =
            math.divide(math.cross(row[(at + 1) % 3].point, row[(at + 2) % 3].point, point), determinant);
        values[0] = math.add(values[0], math.multiply(row[at].y, weight));
        values[1] = math.add(values[1], math.multiply(row[at].blend, weight));
    }
    return values;
}

bool same_layer(const cut_face& left, const cut_face& right) {
    return left.key == right.key && left.material == right.material && left.overlay == right.overlay;
}

bool same_polygon(paint::arithmetic& math, const cut_face& left, const cut_face& right) {
    return std::ranges::equal(left.polygon, right.polygon,
                              [&](wide_xz a, wide_xz b) { return math.compare(a, b) == 0; });
}

struct allowance_report {
    paint_roundoff used;
    std::optional<std::string> exceeded;

    bool record(double value, double ceiling, double& maximum, std::string_view axis, const cut_face& face) {
        if (value < ceiling) {
            maximum = std::max(maximum, value);
            return true;
        }
        std::ostringstream detail;
        detail << std::setprecision(17) << "paint " << axis << " allowance=" << value << " m exceeds " << ceiling
               << " m for " << face.key.owner << " cell size=" << face.cell_metres << " m slope=" << face.slope;
        exceeded = detail.str();
        return false;
    }
};

std::optional<std::string> corner_difference(const cut_face& narrow, const cut_face& whole,
                                             std::span<const wide_xz> corners, bool rounded, paint::arithmetic& math,
                                             allowance_report& allowances) {
    const auto bits = [](float3 normal) {
        return std::array{std::bit_cast<std::uint32_t>(normal.x), std::bit_cast<std::uint32_t>(normal.y),
                          std::bit_cast<std::uint32_t>(normal.z)};
    };
    if (bits(narrow.normal) != bits(whole.normal))
        return "inside terrain cut has different normals";
    const auto height = rounded ? math.add(narrow.height_limit, whole.height_limit) : wide_rational{};
    for (const auto& point : corners) {
        const auto left = at_corner(math, narrow, point);
        const auto right = at_corner(math, whole, point);
        const auto difference = absolute(math, math.subtract(left[0], right[0]));
        if (rounded && difference.sign() != 0 && math.compare(difference, height) <= 0) {
            const khaoz::fp::FpScope fp;
            if (!allowances.record(height.to_double(fp), maximum_height_roundoff, allowances.used.height, "height",
                                   narrow))
                return allowances.exceeded;
        }
        if (math.compare(difference, height) > 0 || math.compare(left[1], right[1]) != 0) {
            const khaoz::fp::FpScope fp;
            std::ostringstream text;
            text << std::setprecision(17) << "terrain cut corner (" << point.x.to_double(fp) << ','
                 << point.z.to_double(fp) << ") height delta=" << difference.to_double(fp)
                 << " limit=" << height.to_double(fp) << " blend narrow=" << left[1].to_double(fp)
                 << " whole=" << right[1].to_double(fp);
            return text.str();
        }
    }
    return std::nullopt;
}

struct edge_limit {
    wide_xz start;
    wide_xz end;
    wide_rational x;
    wide_rational z;
    wide_rational area;
};

wide_rational larger(paint::arithmetic& math, const wide_rational& a, const wide_rational& b) {
    return math.compare(a, b) >= 0 ? a : b;
}

edge_limit limits_for(paint::arithmetic& math, const cut_face& row, std::size_t edge, const cut_face& opposite) {
    const auto& a = row.corners[edge];
    const auto& b = row.corners[(edge + 1) % row.corners.size()];
    wide_rational other_x;
    wide_rational other_z;
    for (const auto& corner : opposite.corners) {
        other_x = larger(math, other_x, corner.step_x);
        other_z = larger(math, other_z, corner.step_z);
    }
    // Sum the two stored-coordinate allowances. Length times perpendicular displacement
    // is |dx| times the z allowance plus |dz| times the x allowance.
    const auto x = math.add(larger(math, a.step_x, b.step_x), other_x);
    const auto z = math.add(larger(math, a.step_z, b.step_z), other_z);
    const auto dx = absolute(math, math.subtract(b.point.x, a.point.x));
    const auto dz = absolute(math, math.subtract(b.point.z, a.point.z));
    return {a.point, b.point, x, z, math.add(math.multiply(dx, z), math.multiply(dz, x))};
}

bool within_edge(paint::arithmetic& math, const edge_limit& edge, std::span<const wide_xz> region) {
    const auto west = math.subtract(math.compare(edge.start.x, edge.end.x) < 0 ? edge.start.x : edge.end.x, edge.x);
    const auto east = math.add(math.compare(edge.start.x, edge.end.x) > 0 ? edge.start.x : edge.end.x, edge.x);
    const auto north = math.subtract(math.compare(edge.start.z, edge.end.z) < 0 ? edge.start.z : edge.end.z, edge.z);
    const auto south = math.add(math.compare(edge.start.z, edge.end.z) > 0 ? edge.start.z : edge.end.z, edge.z);
    return std::ranges::all_of(region, [&](wide_xz point) {
        return math.compare(west, point.x) <= 0 && math.compare(point.x, east) <= 0 &&
               math.compare(north, point.z) <= 0 && math.compare(point.z, south) <= 0 &&
               math.compare(absolute(math, math.cross(edge.start, edge.end, point)), edge.area) <= 0;
    });
}

std::optional<edge_limit> strip_allowance(paint::arithmetic& math, const cut_face& a, const cut_face& b,
                                          std::span<const wide_xz> strip) {
    if (!a.rounding || !b.rounding || a.key != b.key || same_polygon(math, a, b))
        return std::nullopt;
    std::optional<edge_limit> result;
    const auto try_edges = [&](const cut_face& first, const cut_face& second) {
        for (std::size_t i = 0; i < first.corners.size(); ++i) {
            const auto limit = limits_for(math, first, i, second);
            if (within_edge(math, limit, strip) && (!result || math.compare(limit.area, result->area) < 0))
                result = limit;
        }
    };
    try_edges(a, b);
    try_edges(b, a);
    return result;
}

double position_allowance(const edge_limit& edge) {
    const khaoz::fp::FpScope fp;
    return std::hypot(edge.x.to_double(fp), edge.z.to_double(fp));
}

bool covers_at_roundoff(const cut_face& source, std::span<const cut_face> other, water_exact_storage& storage,
                        paint::arithmetic& math, allowance_report& allowances) {
    std::vector<std::vector<wide_xz>> remaining{{source.polygon.begin(), source.polygon.end()}};
    for (const auto& row : other) {
        if (!same_layer(source, row) || !paint::overlaps(math, source.box, row.box))
            continue;
        std::vector<std::vector<wide_xz>> next;
        for (const auto& piece : remaining) {
            auto residue = water_geometry::subtract_convex(storage, {piece, row.polygon});
            for (auto& part : residue)
                next.push_back(std::move(part));
        }
        remaining = std::move(next);
        if (remaining.empty())
            return true;
    }
    for (const auto& strip : remaining) {
        const auto area = water_geometry::signed_area(storage, strip);
        if (area.sign() <= 0)
            continue;
        std::optional<double> least;
        for (const auto& row : other) {
            if (!same_layer(source, row))
                continue;
            const auto limit = strip_allowance(math, source, row, strip);
            if (!limit || math.compare(area, limit->area) > 0)
                continue;
            const auto position = position_allowance(*limit);
            if (!least || position < *least)
                least = position;
        }
        if (!least ||
            !allowances.record(*least, maximum_position_roundoff, allowances.used.position, "position", source))
            return false;
    }
    return true;
}

bool overlaps_at_roundoff(std::span<const cut_face> faces, water_exact_storage& storage, paint::arithmetic& math,
                          allowance_report& allowances) {
    for (std::size_t i = 0; i < faces.size(); ++i)
        for (const auto& other : faces.subspan(i + 1)) {
            const auto& row = faces[i];
            if (!same_layer(row, other) || !paint::overlaps(math, row.box, other.box))
                continue;
            const auto overlap = water_geometry::clip_to_convex(storage, {row.polygon, other.polygon});
            if (overlap.empty())
                continue;
            const auto allowed = strip_allowance(math, row, other, overlap);
            if (!allowed || math.compare(water_geometry::signed_area(storage, overlap), allowed->area) > 0 ||
                !allowances.record(position_allowance(*allowed), maximum_position_roundoff, allowances.used.position,
                                   "position", row))
                return false;
        }
    return true;
}

TEST_CASE("plain terrain cannot use a visible rounding allowance" *
          doctest::test_suite("map_window_oracle_paint_outside")) {
    cut_face face{};
    face.key.owner = "plain-floor";
    face.cell_metres = 524288;
    face.slope = 2;
    allowance_report report;
    CHECK(report.record(maximum_position_roundoff / 2, maximum_position_roundoff, report.used.position, "position",
                        face));
    CHECK_FALSE(
        report.record(maximum_position_roundoff, maximum_position_roundoff, report.used.position, "position", face));
    CHECK(report.record(maximum_height_roundoff / 2, maximum_height_roundoff, report.used.height, "height", face));
    CHECK_FALSE(report.record(maximum_height_roundoff, maximum_height_roundoff, report.used.height, "height", face));
}

} // namespace

paint_cut_equivalence compare_cut_mesh(rendered_windows answers, const space_scope& window,
                                       std::span<const terrain_face_key> affected) {
    water_exact_storage storage(*std::pmr::new_delete_resource());
    paint::arithmetic math(*std::pmr::new_delete_resource());
    allowance_report allowances;
    const cut_mesh narrow(answers.narrow, window, affected, storage, math);
    const cut_mesh whole(answers.whole, window, affected, storage, math);
    std::vector<std::uint8_t> used(whole.faces.size());
    std::vector<cut_face> residual_narrow;
    for (const auto& face : narrow.faces) {
        const auto matching = std::ranges::find_if(whole.faces, [&](const auto& candidate) {
            return !used[static_cast<std::size_t>(&candidate - whole.faces.data())] && same_layer(face, candidate) &&
                   same_polygon(math, face, candidate);
        });
        if (matching == whole.faces.end()) {
            if (!face.rounding)
                return {"inside terrain cut has a different polygon on " + std::string(face.key.owner)};
            residual_narrow.push_back(face);
            continue;
        }
        if (auto difference = corner_difference(face, *matching, face.polygon, false, math, allowances))
            return {std::move(difference)};
        used[static_cast<std::size_t>(matching - whole.faces.begin())] = true;
    }
    std::vector<cut_face> residual_whole;
    for (std::size_t i = 0; i < whole.faces.size(); ++i) {
        if (used[i])
            continue;
        const auto& face = whole.faces[i];
        if (!face.rounding)
            return {"inside terrain cut has a different polygon on " + std::string(face.key.owner)};
        residual_whole.push_back(face);
    }
    if (residual_narrow.empty() && residual_whole.empty())
        return {};
    for (const auto& row : residual_narrow) {
        if (!covers_at_roundoff(row, residual_whole, storage, math, allowances))
            return {
                allowances.exceeded.value_or("narrow material extends beyond the calculated terrain cut allowance")};
        for (const auto& other : residual_whole) {
            if (!same_layer(row, other) || !paint::overlaps(math, row.box, other.box))
                continue;
            const auto intersection = water_geometry::clip_to_convex(storage, {row.polygon, other.polygon});
            if (!intersection.empty())
                if (auto difference = corner_difference(row, other, intersection, true, math, allowances))
                    return {std::move(difference)};
        }
    }
    for (const auto& row : residual_whole)
        if (!covers_at_roundoff(row, residual_narrow, storage, math, allowances))
            return {allowances.exceeded.value_or("whole material extends beyond the calculated terrain cut allowance")};
    if (!overlaps_at_roundoff(residual_narrow, storage, math, allowances) ||
        !overlaps_at_roundoff(residual_whole, storage, math, allowances))
        return {
            allowances.exceeded.value_or("overlapping terrain cut polygons exceed the calculated rounding allowance")};
    return {std::nullopt, true, allowances.used};
}

} // namespace map_window_oracle
