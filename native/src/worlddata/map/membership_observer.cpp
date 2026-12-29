#include "membership_observer.hpp"
#include "common/fp_scope.hpp"
#include "filled.hpp"

#include "membership_observer_input.hpp"
#include "space_geometry.hpp"

#include <algorithm>
#include <limits>
#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

using enum membership_status;

bool above(std::size_t value, std::int32_t limit) noexcept {
    return limit < 0 || value > static_cast<std::size_t>(limit);
}

} // namespace

membership_observer::membership_observer(const membership_prepared_view& scene)
    : scene_(scene), indexed_(scene.indexed_view()),
      work_(scene.parts(), scene.prisms().size(),
            !scene.query_refusal() && (scene.source().has_effective_context || !scene.prisms().empty())
                ? scene.spaces().spaces().size()
                : 0),
      portal_bands_(scene.portals().size()), patch_stamps_(scene.cells().patch_count()),
      cell_stamps_(scene.cells().rows().size()), recount_stamps_(scene.cells().rows().size()),
      opening_stamps_(scene.openings().size()), patch_faces_(scene.cells().patch_count()) {
    auto horizontal_scope = indexed_.scope;
    horizontal_scope.min_y.reset();
    horizontal_scope.max_y.reset();
    scope_status_ = exact_scope(horizontal_scope, scope_);
    if (!scene.query_refusal() &&
        std::ranges::any_of(indexed_.surfaces, [](const auto& surface) { return surface.indoor.has_value(); }))
        span_parents_.resize(scene.spaces().spaces().size());
    active_.reserve(scene.footprints().size());
    demands_.reserve(2 * scene.footprints().size() + 16 * scene.portals().size() + indexed_.surfaces.size());
}

membership_observation membership_observer::query(const map_effective_view& view, membership_frame_point point) {
    if (&view != &scene_.source())
        throw std::invalid_argument("membership observer has a different view");
    const fp::FpScope fp;
    return observe(fp, point);
}

void membership_observer::query(const map_effective_view& view, std::span<const membership_frame_point> points,
                                std::span<membership_observation> into) {
    if (&view != &scene_.source() || points.size() != into.size())
        throw std::invalid_argument("membership batch has a different view or output size");
    const fp::FpScope fp;
    for (std::size_t i = 0; i < points.size(); ++i)
        into[i] = observe(fp, points[i]);
}

membership_observation membership_observer::observe(const fp::FpScope& fp, membership_frame_point point) {
    if (!finite(point))
        throw std::invalid_argument("membership observer point must be finite");
    exact_point world;
    const auto result = [&](membership_status status, std::optional<std::string_view> space = std::nullopt) {
        return membership_observation{status, space, world, indexed_.witness};
    };
    if (observer_world(point, world) != exact_status::ok || scope_status_ != exact_status::ok)
        return result(not_representable);
    const auto xz = horizontal(world);
    const auto& scope = indexed_.scope;
    if (!scope_.horizontal.contains(xz) || (scope.min_y && point.y < *scope.min_y) ||
        (scope.max_y && point.y > *scope.max_y))
        return result(missing_geometry);

    if (indexed_.status == space_acquire_status::capacity_exceeded)
        return result(capacity_exceeded);
    if (indexed_.status == space_acquire_status::not_representable)
        return result(not_representable);
    const bool incomplete = indexed_.status == space_acquire_status::incomplete;
    if ((indexed_.has_effective_context && incomplete) || scene_.room_failure() != membership_room_failure::none)
        return result(missing_geometry);
    if (const auto failure = scene_.query_refusal()) {
        auto answer = result(capacity_exceeded);
        answer.work_refusal = failure;
        return answer;
    }
    if (!scene_.prisms().empty() && incomplete)
        return result(missing_geometry);

    reset();
    if (const auto status = plan(fp, xz); status != resolved)
        return result(status);
    if (!charge_faces())
        return result(capacity_exceeded);
    membership_observer_input input(fp, *this, world);
    membership_point_kernel kernel(input, work_);
    try {
        const auto selection = kernel.query(world.y);
        if (!selection.part)
            return result(selection.status == outside && incomplete ? missing_geometry : selection.status);
        const auto space = input.target(selection.part->space);
        if (const auto status = check_spans(fp, space, xz); status != resolved)
            return result(status);
        return result(resolved, scene_.spaces()[space].record->id);
    } catch (const membership_work_stopped& failure) {
        auto answer = result(capacity_exceeded);
        answer.work_refusal = failure.count;
        return answer;
    }
}

void membership_observer::reset() {
    if (++generation_ == static_cast<std::uint64_t>(std::numeric_limits<std::int64_t>::max())) {
        std::ranges::fill(patch_stamps_, 0);
        std::ranges::fill(cell_stamps_, 0);
        std::ranges::fill(recount_stamps_, 0);
        std::ranges::fill(opening_stamps_, 0);
        generation_ = 1;
    }
    std::ranges::fill(portal_bands_, portal_band{});
    active_.clear();
    demands_.clear();
    validated_ = 0;
}

membership_status membership_observer::plan(const fp::FpScope& fp, exact_xz point) {
    for (const auto& footprint : scene_.footprints()) {
        if (!footprint.contains(fp, point))
            continue;
        const auto& lower = footprint.bounds[0].plan(fp, indexed_, scene_.cells(), point);
        if (const auto status = validate_plan(lower); status != resolved)
            return status;
        const auto& upper = footprint.bounds[1].plan(fp, indexed_, scene_.cells(), point);
        if (const auto status = validate_plan(upper); status != resolved)
            return status;
        const auto& record = std::get<space_footprint>(footprint.record->value);
        active_.push_back({scene_.spaces().find(record.space.id), &lower, &upper});
        add_bound(lower);
        add_bound(upper);
    }
    for (std::size_t i = 0; i < scene_.portals().size(); ++i) {
        const auto& portal = scene_.portals()[i];
        if (!portal.incident(fp, point) || portal.ignored)
            continue;
        auto& band = portal_bands_[i];
        band.bottom = portal.select(fp, portal.bottom, point);
        if (band.bottom == nullptr)
            return invalid;
        if (!add_chain(*band.bottom))
            return capacity_exceeded;
        if (std::get<cave_portal>(portal.record->value).band_top) {
            band.top = portal.select(fp, portal.top, point);
            if (band.top == nullptr)
                return invalid;
            if (!add_chain(*band.top))
                return capacity_exceeded;
        }
    }
    for (const auto& surface : indexed_.surfaces) {
        if (!surface.indoor)
            continue;
        const auto rank = scene_.cells().find(fp, indexed_, surface, point);
        if (rank != no_membership_cell && scene_.cells().rows()[rank].indoor)
            demands_.push_back({rank, no_membership_cell});
    }
    return resolved;
}

bool membership_observer::validate_patch(std::size_t cell) noexcept {
    const auto& geometry = scene_.cells();
    const auto rank = geometry.patch(geometry.rows()[cell].demand.read).rank;
    if (patch_stamps_[rank] == generation_)
        return true;
    if (above(validated_ + 1, indexed_.scope.limits.candidate_patches))
        return false;
    patch_stamps_[rank] = generation_;
    patch_faces_[rank] = 0;
    ++validated_;
    return true;
}

membership_status membership_observer::validate_plan(const membership_bound_plan& bound) noexcept {
    if (bound.validates_patch && bound.cell != no_membership_cell && !validate_patch(bound.cell))
        return capacity_exceeded;
    return bound.status;
}

bool membership_observer::add_chain(const membership_portal_segment& part) {
    for (const auto cell : std::span{part.cells}.first(part.cell_count)) {
        if (!validate_patch(cell))
            return false;
        demands_.push_back({cell, no_membership_cell});
    }
    return true;
}

void membership_observer::add_bound(const membership_bound_plan& bound) {
    if (bound.cell != no_membership_cell && !bound.legacy)
        demands_.push_back({bound.cell, bound.opening, bound.counts_again});
}

bool membership_observer::charge_faces() noexcept {
    std::size_t faces = scene_.prism_vertices();
    const auto& cells = scene_.cells();
    for (const auto entry : demands_) {
        if (!validate_patch(entry.cell))
            return false;
        const auto& cell = cells.rows()[entry.cell];
        const auto patch = cells.patch(cell.demand.read).rank;
        auto& physical_stamp = cell_stamps_[entry.cell];
        if (physical_stamp != generation_) {
            physical_stamp = generation_;
            faces += cell.physical_faces;
            patch_faces_[patch] += cell.physical_faces;
        }
        if (entry.counts_again && recount_stamps_[entry.cell] != generation_) {
            recount_stamps_[entry.cell] = generation_;
            faces += cell.physical_faces;
        }
        if (entry.opening != no_membership_cell) {
            auto& opening_stamp = opening_stamps_[entry.opening];
            if (opening_stamp != generation_) {
                opening_stamp = generation_;
                faces += scene_.openings()[entry.opening].triangles.faces.size();
            }
        }
        if (above(faces, indexed_.scope.limits.inspected_faces) || patch_faces_[patch] > max_faces_per_patch)
            return false;
    }
    return true;
}

membership_status membership_observer::check_spans(const fp::FpScope& fp, std::size_t space, exact_xz point) noexcept {
    if (span_parents_.empty())
        return resolved;
    const auto& spaces = scene_.spaces();
    const auto& cells = scene_.cells();
    std::size_t count = 0;
    for (auto ancestor = space; ancestor != no_space; ancestor = spaces[ancestor].parent)
        span_parents_[count++] = ancestor;
    const auto parents = std::span{span_parents_}.first(count);
    std::ranges::sort(parents);
    for (const auto& surface : indexed_.surfaces) {
        if (!surface.indoor)
            continue;
        const auto parent = spaces.find(filled(surface.indoor).parent_space.id);
        if (!std::ranges::binary_search(parents, parent))
            continue;
        const auto rank = cells.find(fp, indexed_, surface, point);
        if (rank == no_membership_cell || !cells.rows()[rank].indoor)
            continue;
        const auto& spans = cells.rows()[rank].spans;
        std::optional<exact_value> low, high;
        const auto low_status = membership_height(fp, spans[0].faces, point, low);
        const auto high_status = membership_height(fp, spans[1].faces, point, high);
        if (low_status != exact_status::ok || high_status != exact_status::ok)
            return not_representable;
        if (!low || !high)
            return missing_geometry;
    }
    return resolved;
}

} // namespace khaoz::worlddata::map
