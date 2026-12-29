#include "water_region_builder.hpp"

#include "paint_clip.hpp"
#include "water_region_sweep.hpp"
#include "water_region_triangles.hpp"

#include <algorithm>
#include <cmath>
#include <iterator>
#include <memory_resource>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

constexpr std::array kinds{water_region_kind::free_surface, water_region_kind::closed, water_region_kind::unresolved};
constexpr auto free_index = static_cast<std::size_t>(water_region_kind::free_surface);
constexpr auto closed_index = static_cast<std::size_t>(water_region_kind::closed);
constexpr auto unresolved_index = static_cast<std::size_t>(water_region_kind::unresolved);

bool usable(const water_bound_read& bound) {
    return bound.status == space_refinement_status::complete ||
           bound.status == space_refinement_status::missing_geometry;
}

void append(std::vector<water_polygon>& target, std::vector<water_polygon> source) {
    target.insert(target.end(), std::make_move_iterator(source.begin()), std::make_move_iterator(source.end()));
}

water_polygon flatten(std::span<const wide_point> vertices) {
    water_polygon result;
    result.reserve(vertices.size());
    for (const auto& vertex : vertices)
        result.push_back(vertex.xz());
    return result;
}

void lower(paint::arithmetic& math, std::optional<wide_rational>& best, const wide_rational& candidate) {
    if (!best || math.compare(candidate, *best) < 0)
        best = candidate;
}

bool patch_less(patch_key_view a, patch_key_view b) { return key_compare(a, b) < 0; }

} // namespace

water_region_builder::water_region_builder(const fp::FpScope& scope, const map_effective_view& view,
                                           water_domain_shape& domain, exact_value level,
                                           const space_refinement_limits& limits, water_work_meter& meter,
                                           water_exact_storage& storage)
    : scope_(scope), view_(view), domain_(domain), level_(level), limits_(limits), meter_(meter), storage_(storage) {}

void water_region_builder::read_facts(const water_bound_read& read) {
    if (const auto& id = read.surface; id)
        geometry_.surfaces.push_back(*id);
    geometry_.patches.insert(geometry_.patches.end(), read.patches.begin(), read.patches.end());
    if (read.status == space_refinement_status::missing_geometry && !geometry_.unresolved)
        geometry_.unresolved = read.gap;
}

std::optional<water_bound_gap> water_region_builder::add(std::string_view space, std::string_view footprint_id,
                                                         const water_footprint_rect& rect) {
    const auto& domain = domain_.extent;
    const membership_rect window{
        {std::max(rect.world.minimum.x, domain.minimum.x), std::max(rect.world.minimum.z, domain.minimum.z)},
        {std::min(rect.world.maximum.x, domain.maximum.x), std::min(rect.world.maximum.z, domain.maximum.z)},
    };
    if (window.minimum.x >= window.maximum.x || window.minimum.z >= window.maximum.z)
        return std::nullopt;

    const auto& footprint = *rect.first;
    const auto lower_read =
        read_water_bound(scope_, view_, {footprint_id, footprint, footprint.lower, window}, limits_, meter_, false);
    read_facts(lower_read);
    if (!usable(lower_read))
        return lower_read.gap;

    std::optional<water_bound_read> upper_read;
    if (footprint.upper.kind != bound_kind::open_top) {
        upper_read =
            read_water_bound(scope_, view_, {footprint_id, footprint, footprint.upper, window}, limits_, meter_, true);
        read_facts(*upper_read);
        if (!usable(*upper_read))
            return upper_read->gap;
    }

    water_exact_storage scratch(*std::pmr::new_delete_resource());
    const water_region_cells bed(view_, lower_read, scratch);
    std::optional<water_region_cells> roof;
    if (const auto& high = upper_read; high)
        roof.emplace(view_, *high, scratch);
    const water_geometry::bounds box{wide_xz::from(rect.world.minimum), wide_xz::from(rect.world.maximum)};
    for (auto& piece : domain_.pieces) {
        for (const auto& part : piece.convex_parts(scope_, meter_.pairs())) {
            meter_.pairs().charge(1);
            const auto clipped = water_geometry::clip_to_rect(scratch, part.ring, box);
            if (!clipped.empty())
                compose(space, clipped, lower_read, upper_read ? &*upper_read : nullptr, bed, roof ? &*roof : nullptr);
        }
    }
    return std::nullopt;
}

void water_region_builder::compose(std::string_view space, std::span<const wide_xz> part,
                                   const water_bound_read& lower_read, const water_bound_read* upper_read,
                                   const water_region_cells& bed, const water_region_cells* roof) {
    auto& memory = *std::pmr::new_delete_resource();
    water_exact_storage scratch(memory);
    paint::arithmetic math(memory);
    std::vector<water_polygon> lower_gaps;
    std::optional<wide_rational> deepest;
    sweep_water_bound(scratch, part, bed, lower_gaps,
                      {[&](const water_region_face& face, std::span<const wide_xz> piece, bool whole) {
                           if (whole)
                               lower(math, deepest, face.minimum_y);
                           else
                               for (const auto& point : piece)
                                   lower(math, deepest, water_wide_height(scratch, face.triangle, point));
                       },
                       [&](const wide_rational& legacy) { lower(math, deepest, legacy); }},
                      meter_);
    if (deepest && (!geometry_.deepest || math.compare(*deepest, *geometry_.deepest) < 0))
        geometry_.deepest = storage_.keep(*deepest);

    std::vector<water_polygon> tops, ceilings, upper_gaps;
    if (roof == nullptr) {
        tops.emplace_back(part.begin(), part.end());
    } else {
        sweep_water_bound(scratch, part, *roof, upper_gaps,
                          {[&](const water_region_face& face, std::span<const wide_xz> piece, bool whole) {
                               std::vector<wide_point> lifted;
                               lifted.reserve(piece.size());
                               if (whole) {
                                   for (const auto point : face.triangle)
                                       lifted.push_back(wide_point::from(point));
                               } else {
                                   for (const auto& point : piece)
                                       lifted.push_back(
                                           {point.x, water_wide_height(scratch, face.triangle, point), point.z});
                               }
                               const auto level = wide_rational::from(level_);
                               const auto divided = water_geometry::split_at_height(scratch, lifted, level);
                               if (const auto& above = divided.above; above)
                                   tops.push_back(flatten(*above));
                               if (const auto& below = divided.at_or_below; below) {
                                   ceilings.push_back(flatten(*below));
                               } else {
                                   std::vector<wide_xz> ties;
                                   for (const auto& vertex : lifted)
                                       if (vertex.y == level)
                                           ties.push_back(vertex.xz());
                                   std::ranges::sort(ties, [&](const wide_xz& a, const wide_xz& b) {
                                       const auto x = math.compare(a.x, b.x);
                                       return x == 0 ? math.compare(a.z, b.z) < 0 : x < 0;
                                   });
                                   if (!ties.empty()) {
                                       exact_xz first, last;
                                       if (ties.front().try_narrow(first) != exact_status::ok ||
                                           ties.back().try_narrow(last) != exact_status::ok)
                                           throw paint::precision_error{};
                                       geometry_.closed_contours.push_back(
                                           {space, {}, storage_.keep(ties.front()), storage_.keep(ties.back())});
                                   }
                               }
                           },
                           [](const wide_rational&) {}},
                          meter_);
    }

    auto lower_only = subtract_water_gaps(scratch, std::move(lower_gaps), upper_gaps, meter_.pairs());
    auto& regions = regions_[space];
    const auto keep = [&](std::size_t kind, std::vector<water_polygon> polygons) {
        for (auto& polygon : polygons)
            for (auto& point : polygon)
                point = storage_.keep(point);
        append(regions[kind], std::move(polygons));
    };
    keep(free_index, subtract_water_gaps(scratch, std::move(tops), lower_only, meter_.pairs()));
    keep(closed_index, subtract_water_gaps(scratch, std::move(ceilings), lower_only, meter_.pairs()));
    if (!upper_gaps.empty() || !lower_only.empty()) {
        if (!geometry_.unresolved_detail) {
            geometry_.unresolved_detail = lower_read.gap ? lower_read.gap->detail
                                          : upper_read != nullptr && upper_read->gap
                                              ? upper_read->gap->detail
                                              : "unresolved bound area in space '" + std::string(space) + "'";
        }
        if (!geometry_.unresolved) {
            space_refusal finding(refusal_reason::space_coverage_missing_bound);
            finding.detail.space_id(space).field_path(!upper_gaps.empty() ? "Upper" : "Lower");
            geometry_.unresolved = water_bound_gap{space_refinement_status::missing_geometry, std::move(finding),
                                                   *geometry_.unresolved_detail};
        }
    }
    keep(unresolved_index, std::move(upper_gaps));
    keep(unresolved_index, std::move(lower_only));
}

water_region_geometry water_region_builder::emit() {
    for (auto& [key, kinds_of_space] : regions_) {
        const auto known = fragments_.find(key);
        const auto* fragment = known == fragments_.end() ? nullptr : &known->second.fragment;
        for (const auto kind : kinds) {
            const auto& polygons = kinds_of_space[static_cast<std::size_t>(kind)];
            water_region region{fragment ? fragment->space : key, kind, {}, {}, {}};
            if (fragment != nullptr)
                region.fragment = *fragment;
            for (const auto& polygon : polygons) {
                auto cleaned = clean_water_ring(polygon);
                auto triangles = water_region_fan(scope_, cleaned, level_, fragment != nullptr, meter_);
                region.triangles.insert(region.triangles.end(), triangles.begin(), triangles.end());
                if (fragment != nullptr)
                    region.semantic.push_back(std::move(cleaned));
            }
            if (!region.triangles.empty())
                geometry_.regions.push_back(std::move(region));
        }
    }
    for (auto& [key, fragment] : fragments_)
        geometry_.fragment_bounds.push_back(std::move(fragment));
    return take_evidence();
}

water_region_geometry water_region_builder::take_evidence() {
    std::ranges::sort(geometry_.patches, patch_less);
    std::ranges::sort(geometry_.surfaces, ordinal_less{});
    const auto patch_tail = std::ranges::unique(geometry_.patches);
    geometry_.patches.erase(patch_tail.begin(), patch_tail.end());
    const auto surface_tail = std::ranges::unique(geometry_.surfaces);
    geometry_.surfaces.erase(surface_tail.begin(), surface_tail.end());
    return std::move(geometry_);
}

} // namespace khaoz::worlddata::map
