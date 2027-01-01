#include "map_window_oracle_content.hpp"
#include "map_window_oracle_maps.hpp"

#include "worlddata/map/paint_clip.hpp"
#include "worlddata/map/space_geometry.hpp"
#include "worlddata/map/surface_scope.hpp"
#include "worlddata/map/water_polygon.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <memory_resource>
#include <set>
#include <sstream>
#include <utility>
#include <vector>

namespace map_window_oracle {
namespace {

constexpr std::array kinds_that_must_compare{std::pair{compared_kind::rooms, "rooms"},
                                             std::pair{compared_kind::walls, "walls"},
                                             std::pair{compared_kind::links, "links"},
                                             std::pair{compared_kind::plants, "plants"},
                                             std::pair{compared_kind::seats, "seats"},
                                             std::pair{compared_kind::lights, "lights"},
                                             std::pair{compared_kind::water_bodies, "water bodies"},
                                             std::pair{compared_kind::triangles, "drawn triangles"}};
static_assert(kinds_that_must_compare.size() == static_cast<std::size_t>(compared_kind::count));

class window_geometry {
  public:
    explicit window_geometry(const space_scope& scope)
        : storage_(*std::pmr::new_delete_resource()), math_(*std::pmr::new_delete_resource()) {
        membership_rect rectangle{};
        ready_ = scope_rectangle(scope, rectangle) == exact_status::ok;
        box_ = {wide(rectangle.minimum), wide(rectangle.maximum)};
    }

    bool hits(std::span<const exact_xz> polygon) {
        if (!ready_ || polygon.empty())
            return false;
        std::vector<wide_xz> points;
        points.reserve(polygon.size());
        for (const auto point : polygon)
            points.push_back(wide(point));
        if (!water_geometry::clip_to_rect(storage_, points, box_).empty())
            return true;
        for (std::size_t i = 0; i < points.size(); ++i)
            if (segment_hits(points[i], points[(i + 1) % points.size()]))
                return true;
        return false;
    }

    bool hits_line(const map_effective_view& view, std::span<const lattice_vertex> line) {
        std::vector<exact_xz> points;
        for (const auto& vertex : line) {
            const auto* floor = view.surface(vertex.surface_id);
            if (!floor)
                return false;
            const auto pose = pose_for(floor->pose);
            const auto value = surface_vertex(fp_, floor->ground.frame, pose_ptr(pose), vertex.address);
            const auto* point = std::get_if<exact_xz>(&value);
            if (!point)
                return false;
            points.push_back(*point);
        }
        for (std::size_t i = 1; i < points.size(); ++i)
            if (segment_hits(wide(points[i - 1]), wide(points[i])))
                return true;
        return false;
    }

    bool hits_opening(const map_effective_view& view, const horizontal_opening& opening) {
        const auto* floor = view.surface(opening.patch.surface_id);
        if (!floor)
            return false;
        for (const auto cell : opening.slot_cells) {
            const auto polygon = authored_cell(fp_, *floor, opening.patch, cell);
            if (const auto* points = std::get_if<cell_polygon>(&polygon); points && hits(*points))
                return true;
        }
        return false;
    }

  private:
    static wide_xz wide(exact_xz point) { return {wide_rational::from(point.x), wide_rational::from(point.z)}; }

    bool segment_hits(wide_xz a, wide_xz b) {
        if (!ready_)
            return false;
        wide_rational first;
        auto last = storage_.from_double(1);
        const auto interval = [&](wide_rational start, wide_rational end, wide_rational low, wide_rational high) {
            const auto delta = math_.subtract(end, start);
            if (delta.sign() == 0)
                return math_.compare(low, start) <= 0 && math_.compare(start, high) <= 0;
            auto left = math_.divide(math_.subtract(low, start), delta);
            auto right = math_.divide(math_.subtract(high, start), delta);
            if (delta.sign() < 0)
                std::swap(left, right);
            if (math_.compare(left, first) > 0)
                first = left;
            if (math_.compare(right, last) < 0)
                last = right;
            return math_.compare(first, last) <= 0;
        };
        return interval(a.x, b.x, box_.minimum.x, box_.maximum.x) && interval(a.z, b.z, box_.minimum.z, box_.maximum.z);
    }

    const khaoz::fp::FpScope fp_;
    water_exact_storage storage_;
    paint::arithmetic math_;
    water_geometry::bounds box_;
    bool ready_ = false;
};

bool link_hits(window_geometry& window, const map_effective_view& view, const vertical_link& link,
               std::span<const terrain_canonical_face* const> faces) {
    for (const auto& ref : link.openings) {
        const auto row = view.record(ref);
        const auto* opening = row.record ? std::get_if<horizontal_opening>(&row.record->value) : nullptr;
        if (opening && window.hits_opening(view, *opening))
            return true;
    }
    for (const auto& ref : link.portals) {
        const auto row = view.record(ref);
        const auto* portal = row.record ? std::get_if<cave_portal>(&row.record->value) : nullptr;
        if (portal && window.hits_line(view, portal->interval))
            return true;
    }
    for (const auto& ref : link.geometry_owners) {
        for (const auto* face : faces) {
            if (face->key.owner != ref.id)
                continue;
            const std::array points{horizontal(face->triangle[0]), horizontal(face->triangle[1]),
                                    horizontal(face->triangle[2])};
            if (window.hits(points))
                return true;
        }
    }
    return false;
}

auto in_window_links(window_geometry& window, const map_effective_view& view,
                     std::span<const terrain_canonical_face* const> faces) {
    std::vector<space_indexed_record> result;
    for (const auto& row : view.records) {
        const auto found = view.record(row.reference);
        const auto* link = found.record ? std::get_if<vertical_link>(&found.record->value) : nullptr;
        if (link && link_hits(window, view, *link, faces))
            result.push_back({row.reference.anchor, found.record});
    }
    return result;
}

} // namespace

bool window_contains(const membership_rect& window, float x, float z) {
    exact_xz point;
    return exact_value::from_single(x, point.x) == exact_status::ok &&
           exact_value::from_single(z, point.z) == exact_status::ok && window.contains(point);
}

std::size_t compared_walls(std::span<const terrain_canonical_face* const> faces, const space_scope& scope) {
    window_geometry window(scope);
    std::set<std::string_view> walls;
    for (const auto* face : faces) {
        if (face->role != terrain_face_role::wall || walls.contains(face->key.owner))
            continue;
        const std::array points{horizontal(face->triangle[0]), horizontal(face->triangle[1]),
                                horizontal(face->triangle[2])};
        if (window.hits(points))
            walls.insert(face->key.owner);
    }
    return walls.size();
}

std::optional<std::string> compare_visible_links(const paired_link_views& views, const space_scope& scope,
                                                 compared_content& compared) {
    window_geometry window(scope);
    const auto actual = in_window_links(window, views.narrow.surfaces, views.narrow.faces);
    const auto expected = in_window_links(window, views.whole.surfaces, views.whole.faces);
    std::size_t index = 0;
    for (; index < actual.size() && index < expected.size(); ++index) {
        const auto& left = actual[index];
        const auto& right = expected[index];
        const auto a = surface_record_digest(left.anchor, *left.record);
        const auto b = surface_record_digest(right.anchor, *right.record);
        const auto* first = std::get_if<khaoz::worlddata::digest256>(&a);
        const auto* second = std::get_if<khaoz::worlddata::digest256>(&b);
        if (!first || !second || *first != *second)
            return "different visible link " + std::string(right.record->id);
        ++compared[compared_kind::links];
    }
    if (index != actual.size() || index != expected.size())
        return "visible link missing on one side";
    return std::nullopt;
}

void add_compared(compared_content& total, const compared_content& next) {
    for (const auto& [kind, name] : kinds_that_must_compare)
        total[kind] += next[kind];
}

void report_compared(std::string_view name, const compared_content& counts, bool require_all) {
    std::ostringstream text;
    text << name << " compared";
    for (const auto& [kind, label] : kinds_that_must_compare) {
        text << " " << label << '=' << counts[kind];
        if (require_all)
            CHECK_MESSAGE(counts[kind] > 0, (std::string("No ") + label + " compared inside any window"));
    }
    MESSAGE(text.str());
}

void report_family(map_kind family, const compared_content& counts, bool require_present) {
    using kind = compared_kind;
    std::array<bool, static_cast<std::size_t>(kind::count)> possible{};
    const auto declare = [&](std::initializer_list<kind> kinds) {
        for (const auto kind : kinds)
            possible[static_cast<std::size_t>(kind)] = true;
    };
    switch (family) {
    case map_kind::grid:
    case map_kind::far_chain:
    case map_kind::paint:
    case map_kind::filled:
    case map_kind::turned:
    case map_kind::scaled:
    case map_kind::cancelled:
        declare({kind::triangles});
        break;
    case map_kind::far_wall:
    case map_kind::far_strip:
        declare({kind::walls, kind::triangles});
        break;
    case map_kind::seat:
        declare({kind::seats});
        break;
    case map_kind::far_ring:
        declare({kind::rooms});
        break;
    case map_kind::portal_link:
        declare({kind::links, kind::triangles});
        break;
    case map_kind::plants:
        declare({kind::plants, kind::walls, kind::triangles});
        break;
    case map_kind::water:
        declare({kind::water_bodies});
        break;
    case map_kind::buildings:
        declare({kind::rooms, kind::lights, kind::triangles});
        break;
    case map_kind::split_ceiling:
        declare({kind::triangles});
        break;
    case map_kind::count:
        return;
    }
    const auto name = kind_name(family);
    std::ostringstream message;
    message << name << " does not exercise";
    for (const auto& [kind, label] : kinds_that_must_compare) {
        if (!possible[static_cast<std::size_t>(kind)])
            message << ' ' << label;
        else if (require_present)
            CHECK_MESSAGE(counts[kind] > 0, (std::string(name) + " did not compare " + label + " inside its windows"));
    }
    MESSAGE(message.str());
    report_compared(name, counts);
    if (require_present) {
        constexpr std::size_t wall_probes = 5;
        if (family == map_kind::far_wall || family == map_kind::far_strip || family == map_kind::plants)
            CHECK_MESSAGE(counts[kind::walls] >= wall_probes,
                          (std::string(name) + " needs a wall comparison at each physical crossing"));
        if (family == map_kind::portal_link)
            CHECK_MESSAGE(counts[kind::links] >= wall_probes,
                          (std::string(name) + " needs link comparisons at the portal and opening"));
    }
}

} // namespace map_window_oracle
