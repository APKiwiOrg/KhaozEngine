#include "membership_observer_input.hpp"

#include "filled.hpp"
#include "ground_legacy.hpp"
#include "ground_query.hpp"
#include "membership_patch_geometry.hpp"
#include "space_geometry.hpp"

#include <array>

namespace khaoz::worlddata::map {

membership_observer_input::membership_observer_input(const fp::FpScope& fp, const membership_observer& observer,
                                                     exact_point point) noexcept
    : fp_(fp), observer_(observer), scene_(observer.scene_), spaces_(scene_.spaces()), point_(horizontal(point)),
      y_(point.y) {}

std::size_t membership_observer_input::portal_count() const noexcept { return scene_.portals().size(); }
std::size_t membership_observer_input::candidate_count() const noexcept { return observer_.active_.size(); }
std::size_t membership_observer_input::prism_count() const noexcept { return scene_.prisms().size(); }
std::size_t membership_observer_input::max_depth() const noexcept {
    return static_cast<std::size_t>(scene_.source().scope.limits.record_depth);
}
bool membership_observer_input::prune_ancestors() const noexcept { return scene_.source().has_effective_context; }

std::size_t membership_observer_input::parent(std::size_t space) const noexcept { return spaces_[space].parent; }
std::size_t membership_observer_input::owner(std::size_t space) const noexcept { return spaces_[space].owner; }
std::size_t membership_observer_input::target(std::size_t space) const noexcept {
    return spaces_[space].alias == no_space ? space : spaces_[space].alias;
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
bool membership_observer_input::ancestor(std::size_t ancestor, std::size_t child_space) const noexcept {
    for (auto index = parent(child_space); index != no_space; index = parent(index))
        if (owner(index) == ancestor)
            return true;
    return false;
}

exact_status membership_observer_input::height(const membership_bound_plan& bound,
                                               std::optional<exact_value>& result) const noexcept {
    result.reset();
    if (bound.cell == no_membership_cell)
        return exact_status::ok;
    if (bound.opening != no_membership_cell)
        return membership_height(fp_, scene_.openings()[bound.opening].triangles.faces, point_, result);
    const auto& cell = scene_.cells().rows()[bound.cell];
    if (bound.legacy) {
        const auto& patch = *scene_.source().reads[cell.demand.read].payload;
        if (const auto pose = pose_for(cell.surface->pose)) {
            const auto& ground = filled(scene_.cells().patch(cell.demand.read).validated);
            const auto sampled = [&]() -> lattice_result<exact_value> {
                const auto* charts = scene_.cells().charts(bound.cell);
                if (charts == nullptr)
                    return posed_legacy_height(fp_, ground, *pose, cell.demand.slot, point_);
                const auto side = charts->faces[0].contains(fp_, point_) ? 0U : 1U;
                const auto x = static_cast<float>(charts->faces[side].value_double(fp_, point_));
                const auto z = static_cast<float>(charts->faces[side + 2].value_double(fp_, point_));
                const auto coords = patch_coordinates(ground.patch(), cell.demand.slot);
                const auto metres = legacy_bilinear(fp_, heights_of(ground.patch(), coords.x, coords.z), x, z);
                exact_value local;
                if (exact_value::from_single(metres, local) != exact_status::ok)
                    return exact_status::overflow;
                return pose->height(fp_, local);
            }();
            const auto* placed = std::get_if<exact_value>(&sampled);
            if (placed == nullptr)
                return exact_status::overflow;
            result = *placed;
            return exact_status::ok;
        }
        const auto sampled = legacy_height_metres(cell.surface->ground, patch, point_);
        if (sampled.status != legacy_status::ok)
            return exact_status::overflow;
        return exact_value::from_single(sampled.metres, result.emplace());
    }
    const auto& shape = scene_.cells().patch(cell.demand.read).world();
    face_height first;
    const auto sampled = ground_cell_heights(shape, cell.demand.slot, point_, {&first, 1});
    if (sampled.count != 0) {
        result = first.height;
        return exact_status::ok;
    }
    return sampled.status == answer_status::not_representable ? exact_status::overflow : exact_status::ok;
}

std::optional<membership_part> membership_observer_input::candidate(std::size_t index) {
    const auto& active = observer_.active_[index];
    std::optional<exact_value> lower, upper;
    const auto bottom_status = height(*active.lower, lower);
    const auto top_status = height(*active.upper, upper);
    if (bottom_status != exact_status::ok || top_status != exact_status::ok || !lower ||
        (active.upper->cell != no_membership_cell && !upper)) {
        status_ = bottom_status != exact_status::ok || top_status != exact_status::ok
                      ? membership_status::not_representable
                      : membership_status::missing_geometry;
        return std::nullopt;
    }
    const auto space = target(active.space);
    return membership_part{space,
                           owner(space),
                           *lower,
                           upper,
                           {active.lower->cell, active.lower->opening},
                           {active.upper->cell, active.upper->opening},
                           no_space,
                           no_space,
                           prism_count() == 0 ? active.lower->legacy : std::nullopt,
                           target(space)};
}

std::optional<membership_part> membership_observer_input::portal(std::size_t index) {
    const auto& band = observer_.portal_bands_[index];
    if (band.bottom == nullptr)
        return std::nullopt;
    std::optional<exact_value> lower, upper;
    const auto bottom_status = membership_height(fp_, band.bottom->height.faces, point_, lower);
    const auto top_status =
        band.top == nullptr ? exact_status::ok : membership_height(fp_, band.top->height.faces, point_, upper);
    if (bottom_status != exact_status::ok || top_status != exact_status::ok || !lower ||
        (band.top != nullptr && !upper)) {
        status_ = bottom_status != exact_status::ok || top_status != exact_status::ok
                      ? membership_status::not_representable
                      : membership_status::invalid;
        return std::nullopt;
    }
    if (y_ < *lower || (upper && y_ >= *upper))
        return std::nullopt;
    const auto& portal = std::get<cave_portal>(scene_.portals()[index].record->value);
    const auto space = spaces_.find(portal.to_space.id);
    return membership_part{space, target(space), *lower, upper, {}, {}, no_space, no_space, {}, no_space};
}

std::size_t membership_observer_input::prism_owner(std::size_t index) const noexcept {
    return scene_.prisms()[index].owner;
}
std::size_t membership_observer_input::prism_parent(std::size_t index) const noexcept {
    return scene_.prisms()[index].parent;
}
bool membership_observer_input::prism_contains(std::size_t index) const noexcept {
    return scene_.prisms()[index].contains(fp_, point_);
}

std::pair<exact_value, exact_value> membership_observer_input::prism_heights(std::size_t index) const noexcept {
    const auto& prism = scene_.prisms()[index];
    return {prism.lower, prism.upper};
}

membership_part membership_observer_input::child(std::size_t index, std::size_t parent_index,
                                                 const membership_part& root, exact_value low, exact_value high,
                                                 bool parent_low, bool parent_high) const noexcept {
    const auto owner_index = prism_owner(index);
    return {owner_index,
            owner_index,
            low,
            high,
            parent_low ? root.lower_source : membership_boundary_source{},
            parent_high ? root.upper_source : membership_boundary_source{},
            parent_index,
            index,
            {},
            no_space};
}

int membership_observer_input::direction(const membership_part& part, bool upper) const noexcept {
    const auto source = upper ? part.upper_source : part.lower_source;
    if (source.opening != no_membership_cell)
        return membership_direction(fp_, scene_.openings()[source.opening].triangles.faces, point_);
    if (source.cell == no_membership_cell)
        return 0;
    const auto& cell = scene_.cells().rows()[source.cell];
    const auto& shape = scene_.cells().patch(cell.demand.read).world();
    const auto& rect = shape.rectangle;
    const auto slot = cell.demand.slot;
    const auto offset = static_cast<std::size_t>((slot / 64 - rect.min_z) * rect.width + slot % 64 - rect.min_x);
    const auto first = shape.first_face[offset], end = shape.first_face[offset + 1];
    std::array<std::byte, 4 * exact_affine::storage_bytes> bytes;
    bool closed = false;
    int fallback = 0;
    for (auto i = first; i < end; ++i) {
        const auto& face = shape.faces[i];
        const std::array triangle{shape.exact[face.a], shape.exact[face.b], shape.exact[face.c]};
        membership_triangle exact;
        if (membership_triangle::prepare(fp_, triangle, bytes, exact) != exact_status::ok ||
            !exact.contains(fp_, point_))
            continue;
        if (exact.contains(fp_, point_, true))
            return exact.direction();
        if (!closed) {
            closed = true;
            fallback = exact.direction();
        }
    }
    return fallback;
}

membership_part membership_observer_input::carve(membership_part part, exact_value lower,
                                                 std::optional<exact_value> upper, const membership_part*,
                                                 const membership_part*) noexcept {
    part.lower = lower;
    part.upper = upper;
    return part;
}

} // namespace khaoz::worlddata::map
