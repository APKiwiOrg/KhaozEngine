#include "membership_preflight.hpp"

#include "membership_byte_sizes.hpp"

#include "membership_coordinates.hpp"
#include "membership_patch_geometry.hpp"
#include "membership_prism.hpp"
#include "membership_work_limit.hpp"
#include "space_geometry.hpp"

#include <algorithm>
#include <cmath>
#include <limits>
#include <set>

namespace khaoz::worlddata::map {

namespace {

using enum membership_prepare_status;
const membership_prepare_failure bad{invalid, {}};
const membership_prepare_failure capacity{capacity_exceeded, {}};
const membership_prepare_failure precision{not_representable, {}};

std::vector<std::string_view> sorted_ids(std::span<const std::string_view> ids) {
    std::vector<std::string_view> sorted(ids.begin(), ids.end());
    std::ranges::sort(sorted);
    return sorted;
}

bool same_record(record_ref a, record_ref b) noexcept { return a.anchor == b.anchor && a.id == b.id; }

bool opening_valid(const map_effective_view& view, const horizontal_opening& opening) noexcept {
    const auto acquired = view.patch(opening.patch);
    if (opening.slot_cells.empty() || opening.slot_cells.size() > 4096 ||
        acquired.status != surface_patch_status::present || acquired.payload == nullptr)
        return false;
    cell_mask seen;
    const auto& patch = acquired.payload->data();
    for (const auto slot : opening.slot_cells) {
        const auto cell = patch_coordinates(patch, slot);
        if (seen.contains(slot) || !seen.add(slot) || !patch_has_cell(patch, cell) || patch_present(patch, cell))
            return false;
    }
    return true;
}

std::optional<membership_prepare_failure> check_chain(const fp::FpScope& scope, const map_effective_view& view,
                                                      record_ref reference) {
    const auto found = view.record(reference);
    const auto* chain = found.record == nullptr ? nullptr : std::get_if<boundary_chain>(&found.record->value);
    if (chain == nullptr || chain->vertices.size() < 2 || chain->vertices.size() > 4097 ||
        ((chain->kind == chain_kind::surface_edge) != chain->source_patch.has_value()))
        return bad;
    if (chain->source_patch && view.patch(*chain->source_patch).payload == nullptr)
        return bad;

    for (const auto& vertex : chain->vertices) {
        const auto* surface = view.surface(vertex.vertex.surface_id);
        exact_xz point;
        if (surface == nullptr || ((chain->kind == chain_kind::authored) != vertex.height_units.has_value()) ||
            membership_world(surface->ground.frame, vertex.vertex.address, point) != exact_status::ok)
            return bad;
        exact_value units, height;
        exact_value::make(vertex.height_units.value_or(0), 1, units);
        if (frame_metres(surface->ground.frame, units, height) != exact_status::ok)
            return bad;
        const auto placed = placed_point(scope, *surface, {point.x, height, point.z});
        if (prepared_geometry_value(placed) == nullptr)
            return bad;
    }
    return std::nullopt;
}

std::optional<membership_prepare_failure> check_patch(const fp::FpScope& scope, const effective_surface& surface,
                                                      const validated_ground& validated) {
    const auto pose = pose_for(surface.pose);
    const auto anchor_value = submission_anchor_of(validated);
    const auto* anchor = prepared_geometry_value(anchor_value);
    if (anchor == nullptr)
        return precision;
    const membership_patch_geometry geometry(scope, validated, *anchor);
    const auto& patch = geometry.patch();
    const auto& rectangle = patch.rectangle;
    ground_vertex corner;
    for (std::int32_t z = 0; z <= rectangle.depth; ++z)
        for (std::int32_t x = 0; x <= rectangle.width; ++x)
            if (!geometry.corner({x, z}, corner))
                return precision;
    std::array<exact_value, 2> span_offsets{};
    if (surface.indoor) {
        const std::array offsets{surface.indoor->lower_offset_units, surface.indoor->upper_offset_units};
        for (std::size_t i = 0; i < offsets.size(); ++i) {
            exact_value units;
            exact_value::make(offsets[i], 1, units);
            if (frame_metres(surface.ground.frame, units, span_offsets[i]) != exact_status::ok)
                return precision;
        }
    }
    const auto valid = [&](const ground_vertex& a, const ground_vertex& b, const ground_vertex& c) {
        surface_triangle triangle{a.exact, b.exact, c.exact};
        if (!membership_normal(scope, a, b, c) || !place_triangle(scope, pose_ptr(pose), triangle) ||
            exact_affine::orientation(scope, horizontal(triangle[0]), horizontal(triangle[1]), horizontal(triangle[2]))
                    .sign == 0)
            return false;
        if (surface.indoor)
            for (const auto* vertex : {&a, &b, &c})
                for (const auto offset : span_offsets) {
                    exact_value raised;
                    if (vertex->exact.y.add(offset, raised) != exact_status::ok ||
                        (pose && prepared_geometry_value(pose->height(scope, raised)) == nullptr))
                        return false;
                }
        return true;
    };
    std::array<membership_parent_vertices, max_cell_triangles> parents;
    std::array<ground_vertex, max_parent_children> boundary;
    for (std::int32_t z = 0; z < rectangle.depth; ++z)
        for (std::int32_t x = 0; x < rectangle.width; ++x) {
            std::size_t count = 0;
            if (!geometry.parents({x, z}, parents, count))
                return precision;
            for (const auto& parent : std::span{parents}.first(count)) {
                std::size_t vertices = 0;
                if (!geometry.boundary({x, z}, parent, boundary, vertices))
                    return precision;
                if (vertices == 3) {
                    if (!valid(boundary[0], boundary[1], boundary[2]))
                        return precision;
                    continue;
                }
                ground_vertex centre;
                if (!geometry.centre({x, z}, parent, centre))
                    return precision;
                for (std::size_t i = 0; i < vertices; ++i)
                    if (!valid(centre, boundary[i], boundary[(i + 1) % vertices]))
                        return precision;
            }
        }
    return std::nullopt;
}

} // namespace

std::optional<validated_ground> membership_inventory::ground(const map_effective_view& view,
                                                             std::size_t read) const noexcept {
    const auto& row = view.reads[read];
    if (checked_patches == 0 || row.status != surface_patch_status::present || row.payload == nullptr)
        return std::nullopt;
    const auto* surface = view.surface(row.key.surface_id);
    if (surface == nullptr || surface->ground.role == static_cast<std::uint8_t>(surface_role::paint_override))
        return std::nullopt;
    return validated_ground::checked_before(surface->ground, *row.payload);
}

membership_inventory count_membership(const map_effective_view& view,
                                      std::span<const topology_record* const> records) noexcept {
    membership_inventory result;
    for (const auto* row : records) {
        if (row == nullptr)
            continue;
        result.footprints += std::holds_alternative<space_footprint>(row->value);
        result.portals += std::holds_alternative<cave_portal>(row->value);
        if (const auto* prism = std::get_if<prism_domain>(&row->value)) {
            ++result.prisms;
            result.prism_vertices += prism_vertex_count(prism->footprint);
        }
    }
    result.query_refusal =
        membership_prism_refusal({.records = result.prisms, .corners = result.prism_vertices}, view.scope.limits);
    return result;
}

membership_inventory_result measure_membership(const map_effective_view& view,
                                               std::span<const topology_record* const> records,
                                               const membership_space_index& spaces, membership_inventory counted) {
    if (!view.witness.complete || view.status != space_acquire_status::complete)
        return bad;
    auto& result = counted;
    if (result.query_refusal)
        return result;

    const auto max_parts = max_membership_parts;
    auto parts = result.footprints > max_parts / (result.prisms + 1)
                     ? max_parts
                     : std::max(std::size_t{1}, result.footprints * (result.prisms + 1));
    std::vector<std::size_t> owner_counts(spaces.spaces().size());
    std::vector<std::size_t> prism_owners;
    prism_owners.reserve(result.prisms);
    for (const auto* row : records)
        if (row != nullptr)
            if (const auto* prism = std::get_if<prism_domain>(&row->value)) {
                if (!std::isfinite(prism->lower_y) || !std::isfinite(prism->upper_y) ||
                    prism->lower_y >= prism->upper_y)
                    return bad;
                const auto space = spaces.anchored(view, prism->space);
                const auto owner = space == no_space ? no_space : spaces[space].owner;
                prism_owners.push_back(owner);
                if (owner != no_space)
                    ++owner_counts[owner];
            }
    for (const auto owner : prism_owners) {
        if (owner == no_space)
            return bad;
        const auto ways = owner_counts[owner];
        owner_counts[owner] = 1;
        if (ways > 1)
            parts = parts > max_parts / ways ? max_parts : parts * ways;
    }
    result.parts = parts;
    if (result.footprints == 0 && result.prisms == 0 && result.portals == 0 &&
        std::ranges::none_of(view.surfaces, [](const auto& row) { return row.indoor.has_value(); }))
        return result;
    for (const auto& read : view.reads) {
        if (read.status != surface_patch_status::present || read.payload == nullptr)
            continue;
        const auto* surface = view.surface(read.key.surface_id);
        if (surface == nullptr)
            return bad;
        if (surface->ground.role == static_cast<std::uint8_t>(surface_role::paint_override))
            continue;
        std::int64_t faces = 0;
        const auto checked = validated_ground::for_membership(surface->ground, *read.payload, faces);
        if (prepared_geometry_value(checked) == nullptr)
            return faces > max_faces_per_patch ? capacity : bad;
        ++result.checked_patches;
    }
    return result;
}

std::optional<membership_prepare_failure> preflight_membership(const fp::FpScope& scope, const map_effective_view& view,
                                                               std::span<const topology_record* const> records,
                                                               const membership_space_index& spaces,
                                                               const membership_inventory& inventory,
                                                               membership_prepare_limits workspace) {
    const auto& intent = view.building;
    auto listed = workspace;
    if (!reserve_membership_bytes(intent.roof_ids.size(), membership_byte_sizes::id, listed.bytes,
                                  listed.byte_refusal) ||
        !reserve_membership_bytes(intent.roof_group_ids.size(), membership_byte_sizes::id, listed.bytes,
                                  listed.byte_refusal))
        return capacity;
    const auto roof_ids = sorted_ids(intent.roof_ids);
    const auto group_ids = sorted_ids(intent.roof_group_ids);
    if (std::ranges::adjacent_find(roof_ids) != roof_ids.end() ||
        std::ranges::adjacent_find(group_ids) != group_ids.end())
        return bad;
    for (const auto& link : intent.roof_links) {
        exact_value threshold;
        if (exact_value::from_single(link.above_y, threshold) != exact_status::ok)
            return precision;
        if (!std::ranges::binary_search(roof_ids, link.roof) ||
            std::ranges::any_of(link.groups,
                                [&](std::string_view group) { return !std::ranges::binary_search(group_ids, group); }))
            return bad;
    }
    return preflight_membership_geometry(scope, view, records, spaces, inventory, listed);
}

std::optional<membership_prepare_failure>
preflight_membership_geometry(const fp::FpScope& scope, const map_effective_view& view,
                              std::span<const topology_record* const> records, const membership_space_index& spaces,
                              const membership_inventory& inventory, membership_prepare_limits workspace) {
    if (inventory.query_refusal)
        return std::nullopt;

    namespace charge = membership_byte_sizes;
    static_assert(sizeof(record_ref) <= charge::record_reference);
    if (!reserve_membership_bytes(inventory.prisms, charge::prism_storey, workspace.bytes, workspace.byte_refusal))
        return capacity;
    const membership_prism_storeys storeys(view, records, inventory.prisms);
    std::optional<std::set<record_ref, record_reference_less>> checked_chains;
    const auto once = [&](record_ref ref) -> std::optional<membership_prepare_failure> {
        constexpr auto node_bytes = charge::record_reference + charge::tree_links;
        if (!checked_chains) {
            if (!reserve_membership_bytes(1, node_bytes, workspace.bytes, workspace.byte_refusal))
                return capacity;
            checked_chains.emplace();
        }
        const auto at = checked_chains->lower_bound(ref);
        if (at != checked_chains->end() && same_record(*at, ref))
            return std::nullopt;
        if (!reserve_membership_bytes(1, node_bytes, workspace.bytes, workspace.byte_refusal))
            return capacity;
        checked_chains->emplace_hint(at, ref);
        return check_chain(scope, view, ref);
    };
    for (std::size_t i = 0; i < records.size(); ++i) {
        const auto* row = records[i];
        if (row == nullptr)
            return bad;
        if (std::holds_alternative<space_record>(row->value)) {
            const auto space = spaces.find(row->id);
            if (!spaces[space].parent_valid || spaces[space].owner == no_space)
                return bad;
        }
        if (const auto* footprint = std::get_if<space_footprint>(&row->value))
            if (spaces.anchored(view, footprint->space) == no_space ||
                view.surface(footprint->lattice.surface_id) == nullptr)
                return bad;
        if (const auto* opening = std::get_if<horizontal_opening>(&row->value);
            opening != nullptr && !opening_valid(view, *opening))
            return bad;
        if (const auto* prism = std::get_if<prism_domain>(&row->value)) {
            const auto space = spaces.anchored(view, prism->space);
            if (space == no_space || spaces.anchored(view, prism->parent) == no_space || !storeys.fits(view, *prism))
                return bad;
            const auto& room = std::get<space_record>(spaces[space].record->value);
            if (room.kind != space_kind::room || !room.parent || !same_record(*room.parent, prism->parent))
                return bad;
            const auto pose = pose_for(view.records[i].pose);
            const auto heights = placed_prism_heights(scope, *prism, pose_ptr(pose));
            if (prepared_geometry_value(heights) == nullptr) {
                const auto* error = std::get_if<refusal>(&heights);
                return error != nullptr && error->reason == refusal_reason::space_prism_separation_invalid ? bad
                                                                                                           : precision;
            }
            if (auto failure = check_prism_domain(scope, prism->footprint, pose_ptr(pose)))
                return failure;
        }
        if (const auto* portal = std::get_if<cave_portal>(&row->value)) {
            if (portal->interval.size() < 2 || spaces.anchored(view, portal->from_space) == no_space ||
                spaces.anchored(view, portal->to_space) == no_space)
                return bad;
            if (const auto failure = once(portal->band_bottom))
                return failure;
            if (portal->band_top)
                if (const auto failure = once(*portal->band_top))
                    return failure;
        }
    }
    for (std::size_t i = 0; i < view.reads.size(); ++i)
        if (const auto patch = inventory.ground(view, i))
            if (const auto failure = check_patch(scope, *view.surface(view.reads[i].key.surface_id), *patch))
                return failure;
    return std::nullopt;
}

} // namespace khaoz::worlddata::map
