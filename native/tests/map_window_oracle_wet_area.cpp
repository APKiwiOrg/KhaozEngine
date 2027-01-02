#include "map_window_oracle_wet_area.hpp"

#include "worlddata/map/paint_clip.hpp"
#include "worlddata/map/water_exact.hpp"
#include "worlddata/map/water_polygon.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstdint>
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

struct covered_water {
    const wet_area& water;
    const wet_area& cover;
};

std::optional<std::string> first_uncovered(const khaoz::fp::FpScope& fp, covered_water areas, const scene_box& window) {
    for (const auto& [layer, triangles] : areas.water) {
        const auto at = areas.cover.find(layer);
        const auto by = at == areas.cover.end() ? std::span<const wet_triangle>{} : std::span(at->second);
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

/// The product cuts water at the ground or not for each cell of its grid, so the raw water is compiled by cells too.
class authored_cells {
  public:
    authored_cells(const khaoz::fp::FpScope& fp, const authored_water& raw) : fp_(fp), raw_(raw) {
        exact_value height;
        if (exact_value::from_single(raw.input.authored.surface_y, height) != exact_status::ok)
            throw paint::precision_error{};
        level_ = raw.input.pose ? paint::take(raw.input.pose->height(fp, height)) : height;
    }

    /// The reason why the raw water has no area, or nothing once every cell of the window is added.
    std::optional<std::string> add(const scene_box& window, wet_area& area) {
        water_pair_budget pairs;
        auto domain = compile_water_domain(fp_, raw_.input.authored.domain, raw_.input.pose, pairs,
                                           *std::pmr::new_delete_resource());
        auto* shape = std::get_if<water_domain_shape>(&domain);
        if (!shape)
            return "has an invalid domain";
        const double side = water_scoped_request{}.cell_size;
        const auto first = [&](double low, exact_value body) {
            return static_cast<std::int64_t>(std::floor(std::max(low, body.to_double(fp_)) / side));
        };
        const auto last = [&](double high, exact_value body) {
            return static_cast<std::int64_t>(std::ceil(std::min(high, body.to_double(fp_)) / side));
        };
        const auto& [low, high] = shape->extent;
        for (auto z = first(window.min_z, low.z); z < last(window.max_z, high.z); ++z)
            for (auto x = first(window.min_x, low.x); x < last(window.max_x, high.x); ++x) {
                const auto at = [&](std::int64_t step) { return static_cast<double>(step) * side; };
                if (auto problem = add_cell(*shape, {at(x), 0, at(z), at(x + 1), 0, at(z + 1)}, pairs, area))
                    return problem;
            }
        return std::nullopt;
    }

  private:
    std::optional<std::string> add_cell(water_domain_shape& body, const scene_box& box, water_pair_budget& pairs,
                                        wet_area& area) {
        water_exact_storage storage(*std::pmr::new_delete_resource());
        const water_geometry::bounds cell{{storage.from_double(box.min_x), storage.from_double(box.min_z)},
                                          {storage.from_double(box.max_x), storage.from_double(box.max_z)}};
        water_domain_shape wet;
        for (auto& piece : body.pieces)
            for (const auto& part : piece.convex_parts(fp_, pairs)) {
                std::vector<exact_xz> ring;
                for (const auto& corner : water_geometry::clip_to_rect(storage, part.ring, cell))
                    if (corner.try_narrow(ring.emplace_back()) != exact_status::ok)
                        return "has a corner that no exact number holds";
                if (!ring.empty())
                    wet.pieces.emplace_back(std::move(ring), wet.pieces.size(), false);
            }
        if (wet.pieces.empty())
            return std::nullopt;
        wet.extent = wet.pieces.front().extent();
        for (const auto& piece : wet.pieces) {
            const auto& [low, high] = piece.extent();
            wet.extent = {{std::min(wet.extent.minimum.x, low.x), std::min(wet.extent.minimum.z, low.z)},
                          {std::max(wet.extent.maximum.x, high.x), std::max(wet.extent.maximum.z, high.z)}};
        }
        const auto compiled = compile_water_body(fp_, raw_.view, raw_.input, raw_.limits,
                                                 water_effective_domain{level_, std::move(wet), {}});
        const auto* water = std::get_if<water_body_geometry>(&compiled);
        if (!water)
            return "refused reason=" + std::to_string(static_cast<unsigned>(std::get<refusal>(compiled).reason));
        if (water->status != water_body_status::complete)
            return std::string(water_body_status_name(water->status)) + ' ' + water->detail;
        for (const auto& region : water->regions.regions)
            for (const auto& triangle : region.triangles)
                area[{region.space, region.kind}].push_back(placed(fp_, triangle));
        return std::nullopt;
    }

    const khaoz::fp::FpScope& fp_;
    const authored_water& raw_;
    exact_value level_;
};

} // namespace

std::optional<std::string> wet_area_difference(const authored_water& raw, std::span<const returned_water> answers,
                                               const scene_box& window) {
    const khaoz::fp::FpScope fp;
    wet_area authored;
    if (auto problem = authored_cells(fp, raw).add(window, authored))
        return problem;
    std::string difference;
    for (const auto& [side, answer] : answers) {
        wet_area given;
        for (const auto index : answer.visible) {
            const auto& cell = answer.acquired[index];
            if (cell.key.body != raw.input.authored.id)
                continue;
            for (const auto& region : cell.regions)
                for (const auto& triangle : region.triangles)
                    given[{cell.key.space, region.kind}].push_back(placed(fp, triangle));
        }
        if (const auto lost = first_uncovered(fp, {.water = authored, .cover = given}, window))
            difference.append(side).append(" lacks ").append(*lost);
        else if (const auto surplus = first_uncovered(fp, {.water = given, .cover = authored}, window))
            difference.append(side).append(" has too much ").append(*surplus);
    }
    return difference.empty() ? std::nullopt : std::optional(std::move(difference));
}

} // namespace map_window_oracle
