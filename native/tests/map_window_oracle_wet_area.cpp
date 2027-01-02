#include "map_window_oracle_wet_area.hpp"

#include "worlddata/map/water_exact.hpp"
#include "worlddata/map/water_polygon.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <map>
#include <memory_resource>
#include <span>
#include <sstream>
#include <utility>
#include <vector>

namespace map_window_oracle {
namespace {

using corners = std::array<wide_xz, 3>;

struct wet_triangle {
    corners ring;
    scene_box box;
};

/// A point belongs to one layer of a room at the level of the water, so the room and the kind name an area.
using wet_area = std::map<std::pair<std::string_view, water_region_kind>, std::vector<wet_triangle>>;

struct uncovered_water {
    double area = 0;
    double x = 0;
    double z = 0;
};

wet_triangle placed(const khaoz::fp::FpScope& fp, const surface_triangle& triangle) {
    const auto x = std::array{triangle[0].x.to_double(fp), triangle[1].x.to_double(fp), triangle[2].x.to_double(fp)};
    const auto z = std::array{triangle[0].z.to_double(fp), triangle[1].z.to_double(fp), triangle[2].z.to_double(fp)};
    const auto corner = [&](std::size_t at) { return wide_point::from(triangle[at]).xz(); };
    return {{corner(0), corner(1), corner(2)},
            {std::ranges::min(x), 0, std::ranges::min(z), std::ranges::max(x), 0, std::ranges::max(z)}};
}

bool apart(const scene_box& first, const scene_box& second) {
    return first.max_x < second.min_x || second.max_x < first.min_x || first.max_z < second.min_z ||
           second.max_z < first.min_z;
}

void add_uncovered(const khaoz::fp::FpScope& fp, const wet_triangle& water, std::span<const wet_triangle> cover,
                   const scene_box& window, uncovered_water& found) {
    water_exact_storage storage(*std::pmr::new_delete_resource());
    const water_geometry::bounds draw{{storage.from_double(window.min_x), storage.from_double(window.min_z)},
                                      {storage.from_double(window.max_x), storage.from_double(window.max_z)}};
    auto ring = water_geometry::clip_to_rect(storage, water.ring, draw);
    if (ring.empty())
        return;
    if (water_geometry::signed_area(storage, ring).sign() < 0)
        std::ranges::reverse(ring);
    std::vector<std::vector<wide_xz>> rest{std::move(ring)};
    for (const auto& other : cover) {
        if (apart(water.box, other.box))
            continue;
        std::vector<std::vector<wide_xz>> next;
        for (const auto& piece : rest)
            std::ranges::move(water_geometry::subtract_convex(storage, {piece, other.ring}), std::back_inserter(next));
        rest = std::move(next);
        if (rest.empty())
            return;
    }
    for (const auto& piece : rest) {
        found.area += water_geometry::signed_area(storage, piece).to_double(fp);
        found.x = piece.front().x.to_double(fp);
        found.z = piece.front().z.to_double(fp);
    }
}

std::optional<std::string> first_uncovered(const khaoz::fp::FpScope& fp, const wet_area& water, const wet_area& cover,
                                           const scene_box& window) {
    for (const auto& [layer, triangles] : water) {
        const auto at = cover.find(layer);
        const auto by = at == cover.end() ? std::span<const wet_triangle>{} : std::span(at->second);
        uncovered_water found;
        for (const auto& triangle : triangles)
            if (!apart(triangle.box, window))
                add_uncovered(fp, triangle, by, window, found);
        if (found.area == 0)
            continue;
        std::ostringstream text;
        text.precision(9);
        text << found.area << " m2 of kind " << static_cast<unsigned>(layer.second) << " in "
             << (layer.first.empty() ? "no room" : layer.first) << " at " << found.x << ',' << found.z;
        return text.str();
    }
    return std::nullopt;
}

} // namespace

std::optional<std::string> wet_area_difference(const water_region_geometry& raw, const returned_water& returned,
                                               const scene_box& window) {
    const khaoz::fp::FpScope fp;
    wet_area authored;
    wet_area given;
    for (const auto& region : raw.regions)
        for (const auto& triangle : region.triangles)
            authored[{region.space, region.kind}].push_back(placed(fp, triangle));
    for (const auto index : returned.answer.visible) {
        const auto& cell = returned.answer.acquired[index];
        if (cell.key.body != returned.body)
            continue;
        for (const auto& region : cell.regions)
            for (const auto& triangle : region.triangles)
                given[{cell.key.space, region.kind}].push_back(placed(fp, triangle));
    }
    if (auto lost = first_uncovered(fp, authored, given, window))
        return "lacks " + *lost;
    if (auto surplus = first_uncovered(fp, given, authored, window))
        return "has too much " + *surplus;
    return std::nullopt;
}

} // namespace map_window_oracle
