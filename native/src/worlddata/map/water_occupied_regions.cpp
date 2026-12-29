#include "water_region_builder.hpp"

#include "paint_clip.hpp"
#include "polygon_half_plane.hpp"

#include <algorithm>
#include <cmath>
#include <limits>
#include <memory_resource>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

constexpr auto free_index = static_cast<std::size_t>(water_region_kind::free_surface);
constexpr auto closed_index = static_cast<std::size_t>(water_region_kind::closed);

wide_rational height(water_exact_storage& storage, const water_part_boundary& source, const wide_xz& xz) {
    if (!source.height)
        throw paint::precision_error{};
    if (const auto* constant = std::get_if<exact_value>(&*source.height))
        return wide_rational::from(*constant);
    return water_wide_height(storage, std::get<surface_triangle>(*source.height), xz);
}

paint::polygon wet_floor(paint::arithmetic& math, water_exact_storage& storage, std::span<const wide_xz> input,
                         const water_part_boundary& bed, const wide_rational& level) {
    paint::polygon wet(std::pmr::new_delete_resource());
    const auto side = [&](const wide_xz& point, wide_rational& out) {
        out = math.subtract(level, height(storage, bed, point));
        return true;
    };
    const auto keep = [&](wide_xz point) {
        wet.push_back(point);
        return true;
    };
    const auto cross = [&](const wide_xz& a, const wide_xz& b, const wide_rational& from, const wide_rational& to) {
        const auto t = math.divide(from, math.subtract(from, to));
        return keep({math.add(a.x, math.multiply(math.subtract(b.x, a.x), t)),
                     math.add(a.z, math.multiply(math.subtract(b.z, a.z), t))});
    };
    static_cast<void>(clip_polygon_side<wide_xz, wide_rational>(input, 1, side, cross, keep));
    paint::distinct(math, wet);
    return wet;
}

double outward(const fp::FpScope& scope, paint::arithmetic& math, water_exact_storage& scratch,
               const wide_rational& exact, bool lower) {
    const auto candidate = exact.to_double(scope);
    const auto order = math.compare(scratch.from_double(candidate), exact);
    if (lower ? order > 0 : order < 0)
        return std::nextafter(candidate, lower ? -std::numeric_limits<double>::infinity()
                                               : std::numeric_limits<double>::infinity());
    return candidate;
}

scene_box wet_extent(const fp::FpScope& scope, paint::arithmetic& math, water_exact_storage& scratch,
                     const paint::bounds& box, const wide_rational& minimum_y, const wide_rational& maximum_y) {
    return {outward(scope, math, scratch, box.minimum.x, true), outward(scope, math, scratch, minimum_y, true),
            outward(scope, math, scratch, box.minimum.z, true), outward(scope, math, scratch, box.maximum.x, false),
            outward(scope, math, scratch, maximum_y, false),    outward(scope, math, scratch, box.maximum.z, false)};
}

scene_box combine(const scene_box& a, const scene_box& b) {
    return {std::min(a.min_x, b.min_x), std::min(a.min_y, b.min_y), std::min(a.min_z, b.min_z),
            std::max(a.max_x, b.max_x), std::max(a.max_y, b.max_y), std::max(a.max_z, b.max_z)};
}

} // namespace

void water_region_builder::add(const water_occupied_part& part) {
    membership_occupied_part logical{part.space,          {},        {},          {},   part.lower.identity,
                                     part.upper.identity, part.path, part.parent, false};
    const water_region_fragment fragment{occupied_fragment(logical), part.space, part.lower.identity,
                                         part.upper.identity};
    const auto level = wide_rational::from(level_);
    auto& memory = *std::pmr::new_delete_resource();
    for (auto& source : domain_.pieces) {
        for (const auto& domain_part : source.convex_parts(scope_, meter_.pairs())) {
            meter_.pairs().charge(1);
            water_exact_storage scratch(memory);
            paint::arithmetic math(memory);
            const auto clipped = water_geometry::clip_to_convex(scratch, {domain_part.ring, part.polygon});
            if (clipped.empty())
                continue;
            const auto wet = wet_floor(math, scratch, clipped, part.lower, level);
            if (wet.size() < 3 || paint::area_sign(math, wet) == 0)
                continue;

            std::optional<wide_rational> low;
            wide_rational high;
            bool wet_positive = false;
            for (const auto& point : wet) {
                const auto floor = height(scratch, part.lower, point);
                const auto top = part.upper.height ? height(scratch, part.upper, point) : level;
                const auto cap = math.compare(top, level) < 0 ? top : level;
                if (!low || math.compare(cap, high) > 0)
                    high = cap;
                if (!low || math.compare(floor, *low) < 0)
                    low = floor;
                wet_positive |= math.compare(floor, level) < 0;
            }
            if (!wet_positive || !low)
                continue;
            if (!geometry_.deepest || math.compare(*low, *geometry_.deepest) < 0)
                geometry_.deepest = storage_.keep(*low);
            const auto extent = wet_extent(scope_, math, scratch, paint::polygon_bounds(math, wet), *low, high);
            const auto [stored, inserted] =
                fragments_.try_emplace(fragment.id, water_fragment_extent{fragment, extent});
            if (!inserted)
                stored->second.bounds = combine(stored->second.bounds, extent);
            auto& regions = regions_[stored->first];
            const auto reserve_polygon = [&](std::size_t corners) {
                if (auto* work = meter_.scene())
                    work->reserve(24U + 80U * corners);
            };
            if (!part.upper.height) {
                reserve_polygon(wet.size());
                auto& surface = regions[free_index].emplace_back();
                surface.reserve(wet.size());
                for (const auto& point : wet)
                    surface.push_back(storage_.keep(point));
                continue;
            }

            meter_.pairs().charge(1);
            std::vector<wide_point> lifted;
            lifted.reserve(wet.size());
            for (const auto& point : wet)
                lifted.push_back({point.x, height(scratch, part.upper, point), point.z});
            const auto split = water_geometry::split_at_height(scratch, lifted, level);
            const auto append = [&](std::size_t kind, const std::vector<wide_point>& points) {
                reserve_polygon(points.size());
                auto& polygon = regions[kind].emplace_back();
                polygon.reserve(points.size());
                for (const auto& point : points)
                    polygon.push_back(storage_.keep(point.xz()));
            };
            if (const auto& above = split.above; above)
                append(free_index, *above);
            if (const auto& below = split.at_or_below; below) {
                append(closed_index, *below);
            } else {
                std::vector<wide_xz> ties;
                for (const auto& point : lifted)
                    if (point.y == level)
                        ties.push_back(point.xz());
                if (!ties.empty()) {
                    std::ranges::sort(ties, [&](const auto& a, const auto& b) { return math.compare(a, b) < 0; });
                    static_cast<void>(water_drawing_point(scope_, ties.front()));
                    static_cast<void>(water_drawing_point(scope_, ties.back()));
                    geometry_.closed_contours.push_back(
                        {part.space, fragment.id, storage_.keep(ties.front()), storage_.keep(ties.back())});
                }
            }
        }
    }
}

} // namespace khaoz::worlddata::map
