#include "map_window_oracle_clip.hpp"
#include "map_window_oracle.hpp"

#include "worlddata/map/paint_clip.hpp"
#include "worlddata/map/water_polygon.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <iomanip>
#include <limits>
#include <map>
#include <memory_resource>
#include <set>
#include <sstream>
#include <tuple>
#include <vector>

namespace map_window_oracle {
namespace {

using namespace khaoz::worlddata::map;

struct material_face {
    terrain_sheet sheet;
    std::uint16_t base;
    std::uint16_t overlay;

    auto operator<=>(const material_face&) const noexcept = default;
};

struct world_vertex {
    double x;
    double y;
    double z;
    float blend;
    float3 local;
};

struct drawn_face {
    material_face material;
    const terrain_canonical_face* source;
    submission_anchor anchor;
    std::array<world_vertex, 3> vertices;
};

struct square {
    double west;
    double east;
    double north;
    double south;
};

square rectangle(const space_scope& window) {
    const double x = window.frame.x * 128.0;
    const double z = window.frame.z * 128.0;
    return {x + window.minimum.x, x + window.maximum.x, z + window.minimum.z, z + window.maximum.z};
}

water_geometry::bounds exact_square(water_exact_storage& storage, const square& box) {
    return {{storage.from_double(box.west), storage.from_double(box.north)},
            {storage.from_double(box.east), storage.from_double(box.south)}};
}

bool overlaps(const std::array<world_vertex, 3>& vertices, const square& box) {
    const auto x = std::ranges::minmax(vertices, {}, &world_vertex::x);
    const auto z = std::ranges::minmax(vertices, {}, &world_vertex::z);
    return x.min.x <= box.east && x.max.x >= box.west && z.min.z <= box.south && z.max.z >= box.north;
}

auto scene_faces(const rendered_window& answer, const square& box) {
    const auto& scene = answer.mesh;
    std::vector<drawn_face> result;
    for (const auto& part : scene.parts) {
        if (!part.sheet.patch || part.bounds[3] < box.west || part.bounds[0] > box.east || part.bounds[5] < box.north ||
            part.bounds[2] > box.south)
            continue;
        for (std::size_t row = part.face_first; row < part.face_first + part.face_count; ++row) {
            const auto& triangle = scene.mesh.triangles[row];
            const auto source = std::ranges::lower_bound(answer.input.canonical.rows, triangle.face, {},
                                                         [](const auto* row) { return row->key; });
            const auto* canonical =
                source == answer.input.canonical.rows.end() || (*source)->key != triangle.face ? nullptr : *source;
            drawn_face face{{part.sheet, triangle.underlay, triangle.overlay}, canonical, part.anchor, {}};
            for (std::size_t corner = 0; corner < face.vertices.size(); ++corner) {
                const auto& vertex = scene.mesh.vertices[part.vertex_first + scene.mesh.indices[3 * row + corner]];
                face.vertices[corner] = {static_cast<double>(part.anchor.x) + vertex.position.x,
                                         static_cast<double>(part.anchor.y) + vertex.position.y,
                                         static_cast<double>(part.anchor.z) + vertex.position.z, vertex.blend,
                                         vertex.position};
            }
            if (overlaps(face.vertices, box))
                result.push_back(face);
        }
    }
    return result;
}

class clipped_surface {
  public:
    clipped_surface() : memory_(*std::pmr::new_delete_resource()), math_(*std::pmr::new_delete_resource()) {}

    void measure(const terrain_window_input& input, const square& square_metres) {
        const auto clip = exact_square(memory_, square_metres);
        for (const auto& row : input.coverage) {
            const auto* face = input.canonical.rows[row.canonical];
            if (!face->key.patch)
                continue;
            const auto* read = input.acquired.read(*face->key.patch);
            if (!read || read->aside)
                continue;
            const auto material = row.partition.material;
            const auto id = terrain_base_material(material);
            if (id == 0)
                continue;
            const auto overlay = terrain_needs_feather(material) ? material.overlay : std::uint16_t{0};
            water_exact_storage temporary(*std::pmr::new_delete_resource());
            std::vector<wide_xz> points;
            points.reserve(row.partition.polygon.size());
            for (const auto& point : row.partition.polygon)
                points.push_back({wide_rational::from(point.x), wide_rational::from(point.z)});
            const auto area =
                water_geometry::signed_area(temporary, water_geometry::clip_to_rect(temporary, points, clip));
            if (area.sign() == 0)
                continue;
            const material_face key{{face->key.owner, face->key.patch}, id, overlay};
            auto& sum = areas_[key];
            sum = math_.add(sum, area.sign() < 0 ? math_.subtract(wide_rational{}, area) : area);
        }
    }

    const auto& areas() const noexcept { return areas_; }

  private:
    water_exact_storage memory_;
    paint::arithmetic math_;
    std::map<material_face, wide_rational> areas_;
};

std::optional<std::string> area_difference(const clipped_surface& narrow, const clipped_surface& whole) {
    for (const auto& [material, area] : whole.areas()) {
        const auto actual = narrow.areas().find(material);
        if (actual == narrow.areas().end() || !(actual->second == area)) {
            const khaoz::fp::FpScope fp;
            std::ostringstream text;
            text << std::setprecision(17) << "inside paint area " << material.sheet.owner
                 << " material=" << material.base << '/' << material.overlay
                 << " narrow=" << (actual == narrow.areas().end() ? 0 : actual->second.to_double(fp))
                 << " whole=" << area.to_double(fp);
            return text.str();
        }
    }
    if (narrow.areas().size() != whole.areas().size())
        for (const auto& [material, area] : narrow.areas()) {
            if (whole.areas().contains(material))
                continue;
            const khaoz::fp::FpScope fp;
            std::ostringstream text;
            text << std::setprecision(17) << "inside paint area " << material.sheet.owner
                 << " material=" << material.base << '/' << material.overlay << " narrow=" << area.to_double(fp)
                 << " whole=0";
            return text.str();
        }
    return std::nullopt;
}

double local_rounding(const khaoz::fp::FpScope& fp, paint::arithmetic& math, const terrain_canonical_face& face) {
    float maximum = 0;
    for (const auto& point : face.triangle) {
        const auto x = math.subtract(wide_rational::from(point.x), wide_rational::from(face.anchor.x));
        const auto z = math.subtract(wide_rational::from(point.z), wide_rational::from(face.anchor.z));
        maximum = std::max(maximum, static_cast<float>(std::abs(x.to_double(fp))));
        maximum = std::max(maximum, static_cast<float>(std::abs(z.to_double(fp))));
    }
    return (std::nextafter(maximum, std::numeric_limits<float>::infinity()) - maximum) * .5;
}

double rounded_area_bound(const khaoz::fp::FpScope& fp, paint::arithmetic& math, const terrain_canonical_face& face,
                          std::span<const exact_point> polygon) {
    double perimeter = 0;
    for (std::size_t i = 0; i < polygon.size(); ++i) {
        const auto& a = polygon[i];
        const auto& b = polygon[(i + 1) % polygon.size()];
        const auto dx = math.subtract(wide_rational::from(a.x), wide_rational::from(b.x));
        const auto dz = math.subtract(wide_rational::from(a.z), wide_rational::from(b.z));
        perimeter += std::abs(dx.to_double(fp)) + std::abs(dz.to_double(fp));
    }
    const auto step = local_rounding(fp, math, face);
    // Each rounded boundary lies in the strip swept by its endpoint half-steps.
    return 2 * step * (perimeter + 2 * step * static_cast<double>(polygon.size()));
}

struct face_coverage {
    wide_rational expected;
    wide_rational drawn;
    double rounding{};
    double position_roundoff{};
    const terrain_canonical_face* source{};
};

std::optional<std::string> missing_drawn_area(const khaoz::fp::FpScope& fp, water_exact_storage& storage,
                                              paint::arithmetic& math,
                                              const std::map<terrain_face_key, face_coverage>& faces,
                                              const map_effective_view& view, double& used) {
    for (const auto& [key, area] : faces) {
        auto uncovered = math.subtract(area.expected, area.drawn);
        if (uncovered.sign() <= 0)
            continue;
        if (math.compare(uncovered, storage.from_double(area.rounding)) <= 0) {
            if (area.position_roundoff < maximum_position_roundoff) {
                used = std::max(used, area.position_roundoff);
                continue;
            }
            const auto* floor = view.surface(key.owner);
            double cell = 0;
            if (floor) {
                const auto metre = floor->ground.frame.lattice.cell_unit_metres;
                cell = (floor->pose ? floor->pose->scale : 1.0) * metre.numerator / metre.denominator;
            }
            const auto normal = area.source->normal;
            const auto slope = std::hypot(normal.x, normal.z) / std::abs(normal.y);
            std::ostringstream detail;
            detail << std::setprecision(17) << "ground position allowance=" << area.position_roundoff << " m exceeds "
                   << maximum_position_roundoff << " m for " << key.owner << " cell size=" << cell
                   << " m slope=" << slope;
            return detail.str();
        }
        std::ostringstream detail;
        detail << std::setprecision(17) << "drawable floor coverage differs for " << key.owner << " cell "
               << key.primitive << " face=" << static_cast<unsigned>(key.parent) << '/' << key.child
               << " expected=" << area.expected.to_double(fp) << " drawn=" << area.drawn.to_double(fp)
               << " rounding=" << area.rounding;
        if (key.patch)
            detail << " patch=" << key.patch->slot_x << '/' << key.patch->slot_z;
        return detail.str();
    }
    return std::nullopt;
}

} // namespace

terrain_cut_area measure_terrain_cut(rendered_window answer, const space_scope& window) {
    const auto requested = rectangle(window);
    water_exact_storage storage(*std::pmr::new_delete_resource());
    paint::arithmetic math(*std::pmr::new_delete_resource());
    const auto area_in = [&](std::span<const wide_xz> points, const water_geometry::bounds& box) {
        water_exact_storage scratch(*std::pmr::new_delete_resource());
        const auto clipped = water_geometry::clip_to_rect(scratch, points, box);
        const auto area = water_geometry::signed_area(scratch, clipped);
        return area.sign() < 0 ? math.subtract(wide_rational{}, area) : math.copy(area);
    };
    const auto required_box = exact_square(storage, requested);
    wide_rational visible;
    wide_rational hidden;
    const khaoz::fp::FpScope fp;
    std::map<terrain_face_key, face_coverage> faces;
    for (const auto& row : answer.input.coverage) {
        const auto* face = answer.input.canonical.rows[row.canonical];
        if (!face->key.patch || face->role == terrain_face_role::wall)
            continue;
        const auto* read = answer.input.acquired.read(*face->key.patch);
        if (read && read->aside)
            continue;
        std::vector<wide_xz> polygon;
        polygon.reserve(row.partition.polygon.size());
        for (const auto& vertex : row.partition.polygon)
            polygon.push_back({wide_rational::from(vertex.x), wide_rational::from(vertex.z)});
        const auto area = area_in(polygon, required_box);
        if (terrain_base_material(row.partition.material) != 0) {
            visible = math.add(visible, area);
            if (area.sign() > 0) {
                auto& face_area = faces[face->key];
                face_area.expected = math.add(face_area.expected, area);
                face_area.rounding += rounded_area_bound(fp, math, *face, row.partition.polygon);
                face_area.position_roundoff = std::hypot(1.0, 1.0) * local_rounding(fp, math, *face);
                face_area.source = face;
            }
        } else
            hidden = math.add(hidden, area);
    }
    const auto drawn_box = exact_square(storage, requested);
    wide_rational drawn;
    std::size_t triangles = 0;
    std::set<patch_key_view, surface_detail::key_less> soft_patches;
    for (const auto& face : scene_faces(answer, requested)) {
        std::array<wide_xz, 3> polygon;
        for (std::size_t corner = 0; corner < polygon.size(); ++corner) {
            // Their sum in a double rounds more than the mesh does on a very fine floor.
            const auto& local = face.vertices[corner].local;
            polygon[corner] = {math.add(wide_rational::from(face.anchor.x), storage.from_double(local.x)),
                               math.add(wide_rational::from(face.anchor.z), storage.from_double(local.z))};
        }
        const auto area = area_in(polygon, drawn_box);
        triangles += area.sign() > 0;
        const auto is_fractional = [&](const world_vertex& point) {
            return point.blend > 0 && point.blend < 1 && requested.west <= point.x && point.x <= requested.east &&
                   requested.north <= point.z && point.z <= requested.south;
        };
        if (area.sign() > 0 && std::ranges::any_of(face.vertices, is_fractional)) {
            const auto patch = face.material.sheet.patch;
            if (patch)
                soft_patches.insert(*patch);
        }
        drawn = math.add(drawn, area);
        if (face.source) {
            const auto at = faces.find(face.source->key);
            if (at != faces.end())
                at->second.drawn = math.add(at->second.drawn, area);
        }
    }
    double used = 0;
    auto problem = missing_drawn_area(fp, storage, math, faces, answer.input.acquired, used);
    return {visible.to_double(fp), hidden.to_double(fp), drawn.to_double(fp), triangles,
            visible.sign() > 0,    soft_patches.size(),  std::move(problem),  used};
}

bool has_ground_area(const terrain_window_input& input, const terrain_face_key& key) {
    water_exact_storage memory(*std::pmr::new_delete_resource());
    const auto box = exact_square(memory, rectangle(input.acquired.scope));
    for (const auto* face : input.canonical.rows) {
        if (face->key != key)
            continue;
        std::array<wide_xz, 3> points{};
        for (std::size_t i = 0; i < face->triangle.size(); ++i) {
            const auto& point = face->triangle[i];
            points[i] = {wide_rational::from(point.x), wide_rational::from(point.z)};
        }
        if (!water_geometry::clip_to_rect(memory, points, box).empty())
            return true;
    }
    return false;
}

bool has_ground_contact(const terrain_window_input& input, const terrain_face_key& key) {
    water_exact_storage storage(*std::pmr::new_delete_resource());
    paint::arithmetic maths(*std::pmr::new_delete_resource());
    const auto box = exact_square(storage, rectangle(input.acquired.scope));
    const auto hits = [&](wide_xz a, wide_xz b) {
        wide_rational start;
        auto finish = storage.from_double(1);
        const auto axis = [&](wide_rational x, wide_rational y, wide_rational low, wide_rational high) {
            const auto delta = maths.subtract(y, x);
            if (delta.sign() == 0)
                return maths.compare(low, x) <= 0 && maths.compare(x, high) <= 0;
            auto first = maths.divide(maths.subtract(low, x), delta);
            auto last = maths.divide(maths.subtract(high, x), delta);
            if (delta.sign() < 0)
                std::swap(first, last);
            if (maths.compare(first, start) > 0)
                start = first;
            if (maths.compare(last, finish) < 0)
                finish = last;
            return maths.compare(start, finish) <= 0;
        };
        return axis(a.x, b.x, box.minimum.x, box.maximum.x) && axis(a.z, b.z, box.minimum.z, box.maximum.z);
    };
    for (const auto* face : input.canonical.rows) {
        if (face->key != key)
            continue;
        for (std::size_t at = 0; at < face->triangle.size(); ++at) {
            const auto& a = face->triangle[at];
            const auto& b = face->triangle[(at + 1) % face->triangle.size()];
            if (hits({wide_rational::from(a.x), wide_rational::from(a.z)},
                     {wide_rational::from(b.x), wide_rational::from(b.z)}))
                return true;
        }
    }
    return false;
}

std::optional<std::string> inside_material_area_difference(rendered_windows answers, const space_scope& window) {
    const auto box = rectangle(window);
    clipped_surface narrow_areas;
    clipped_surface whole_areas;
    narrow_areas.measure(answers.narrow.input, box);
    whole_areas.measure(answers.whole.input, box);
    return area_difference(narrow_areas, whole_areas);
}

} // namespace map_window_oracle
