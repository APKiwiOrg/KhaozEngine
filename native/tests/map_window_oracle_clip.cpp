#include "map_window_oracle_clip.hpp"

#include "worlddata/map/paint_clip.hpp"
#include "worlddata/map/water_polygon.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <iomanip>
#include <map>
#include <memory_resource>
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
};

struct drawn_face {
    material_face material;
    const terrain_canonical_face* source;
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
            drawn_face face{{part.sheet, triangle.underlay, triangle.overlay}, canonical, {}};
            for (std::size_t corner = 0; corner < face.vertices.size(); ++corner) {
                const auto& vertex = scene.mesh.vertices[part.vertex_first + scene.mesh.indices[3 * row + corner]];
                face.vertices[corner] = {static_cast<double>(part.anchor.x) + vertex.position.x,
                                         static_cast<double>(part.anchor.y) + vertex.position.y,
                                         static_cast<double>(part.anchor.z) + vertex.position.z, vertex.blend};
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

struct point_value {
    material_face material;
    wide_rational height;
    wide_rational blend;
};

wide_rational ground_height(const terrain_canonical_face& source, wide_xz location, paint::arithmetic& math) {
    std::array<wide_xz, 3> vertices{};
    for (std::size_t i = 0; i < vertices.size(); ++i)
        vertices[i] = {wide_rational::from(source.triangle[i].x), wide_rational::from(source.triangle[i].z)};
    const auto total = math.cross(vertices[0], vertices[1], vertices[2]);
    const std::array weights{math.cross(location, vertices[1], vertices[2]),
                             math.cross(vertices[0], location, vertices[2]),
                             math.cross(vertices[0], vertices[1], location)};
    wide_rational sum{};
    for (std::size_t i = 0; i < weights.size(); ++i)
        sum = math.add(sum, math.multiply(weights[i], wide_rational::from(source.triangle[i].y)));
    return math.divide(sum, total);
}

std::vector<point_value> samples(const std::vector<drawn_face>& faces, const square& point, paint::arithmetic& math,
                                 water_exact_storage& storage) {
    std::vector<point_value> result;
    const wide_xz location{storage.from_double(point.west), storage.from_double(point.north)};
    for (const auto& face : faces) {
        if (!overlaps(face.vertices, point))
            continue;
        std::array<wide_xz, 3> vertices{};
        for (std::size_t i = 0; i < vertices.size(); ++i)
            vertices[i] = {storage.from_double(face.vertices[i].x), storage.from_double(face.vertices[i].z)};
        const auto total = math.cross(vertices[0], vertices[1], vertices[2]);
        if (total.sign() == 0)
            continue;
        const std::array weights{math.cross(location, vertices[1], vertices[2]),
                                 math.cross(vertices[0], location, vertices[2]),
                                 math.cross(vertices[0], vertices[1], location)};
        if (std::ranges::any_of(weights, [&](const auto& weight) { return weight.sign() * total.sign() < 0; }))
            continue;
        const auto interpolate = [&](auto member) {
            wide_rational sum{};
            for (std::size_t i = 0; i < weights.size(); ++i)
                sum = math.add(sum, math.multiply(weights[i], storage.from_double(face.vertices[i].*member)));
            return math.divide(sum, total);
        };
        const auto height = face.source ? ground_height(*face.source, location, math) : interpolate(&world_vertex::y);
        result.push_back({face.material, height, interpolate(&world_vertex::blend)});
    }
    const auto less = [&](const point_value& a, const point_value& b) {
        if (a.material != b.material)
            return a.material < b.material;
        if (const auto height = math.compare(a.height, b.height); height != 0)
            return height < 0;
        return math.compare(a.blend, b.blend) < 0;
    };
    const auto equal = [](const point_value& a, const point_value& b) {
        return a.material == b.material && a.height == b.height && a.blend == b.blend;
    };
    std::ranges::sort(result, less);
    const auto duplicate = std::ranges::unique(result, equal);
    result.erase(duplicate.begin(), duplicate.end());
    return result;
}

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
        const auto paint = row.partition.material;
        auto& expected = paint.underlay != 0 || (paint.overlay_covers && paint.overlay != 0) ? visible : hidden;
        expected = math.add(expected, area_in(polygon, required_box));
    }
    const auto drawn_box = exact_square(storage, requested);
    wide_rational drawn;
    std::size_t triangles = 0;
    for (const auto& face : scene_faces(answer, requested)) {
        std::array<wide_xz, 3> polygon;
        for (std::size_t corner = 0; corner < polygon.size(); ++corner) {
            const auto& vertex = face.vertices[corner];
            polygon[corner] = {storage.from_double(vertex.x), storage.from_double(vertex.z)};
        }
        const auto area = area_in(polygon, drawn_box);
        triangles += area.sign() > 0;
        drawn = math.add(drawn, area);
    }
    const khaoz::fp::FpScope fp;
    return {visible.to_double(fp), hidden.to_double(fp), drawn.to_double(fp), triangles, visible.sign() > 0};
}

bool has_ground_area(const terrain_window_input& input, patch_key_view patch) {
    water_exact_storage memory(*std::pmr::new_delete_resource());
    const auto box = exact_square(memory, rectangle(input.acquired.scope));
    for (const auto* face : input.canonical.rows) {
        if (face->key.patch != patch)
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

std::optional<std::string> inside_paint_difference(rendered_windows answers, const space_scope& window) {
    const auto box = rectangle(window);
    const auto narrow = scene_faces(answers.narrow, box);
    const auto whole = scene_faces(answers.whole, box);
    clipped_surface narrow_areas;
    clipped_surface whole_areas;
    narrow_areas.measure(answers.narrow.input, box);
    whole_areas.measure(answers.whole.input, box);
    if (auto difference = area_difference(narrow_areas, whole_areas))
        return difference;
    for (int row = 0; row <= 8; ++row)
        for (int column = 0; column <= 8; ++column) {
            const auto sample_x = box.west + (box.east - box.west) * column / 8;
            const auto sample_z = box.north + (box.south - box.north) * row / 8;
            const square point{sample_x, sample_x, sample_z, sample_z};
            paint::arithmetic math(*std::pmr::new_delete_resource());
            water_exact_storage storage(*std::pmr::new_delete_resource());
            const auto actual = samples(narrow, point, math, storage);
            const auto expected = samples(whole, point, math, storage);
            const auto equal = [](const point_value& a, const point_value& b) {
                return a.material == b.material && a.height == b.height && a.blend == b.blend;
            };
            const auto first = std::ranges::mismatch(actual, expected, equal);
            if (first.in1 == actual.end() && first.in2 == expected.end())
                continue;
            const khaoz::fp::FpScope fp;
            const auto sample = [&](const auto& at, const auto& end) {
                if (at == end)
                    return std::string("<absent>");
                std::ostringstream text;
                text << std::setprecision(17) << at->material.sheet.owner << " material=" << at->material.base << '/'
                     << at->material.overlay << " height=" << at->height.to_double(fp)
                     << " blend=" << at->blend.to_double(fp);
                return text.str();
            };
            std::ostringstream text;
            text << std::setprecision(17) << "inside paint at " << sample_x << ',' << sample_z
                 << " narrow=" << sample(first.in1, actual.end()) << " whole=" << sample(first.in2, expected.end());
            return text.str();
        }
    return std::nullopt;
}

} // namespace map_window_oracle
