#include "support_reach.hpp"

#include "membership_cold_geometry.hpp"
#include "space_geometry.hpp"
#include "space_links.hpp"

#include <algorithm>

namespace khaoz::worlddata::map {
namespace {

bool contains_ref(std::span<const record_ref> parents, const std::optional<record_ref>& ref) noexcept {
    return ref &&
           std::ranges::any_of(parents, [&](record_ref parent) { return compare_record_ref(parent, *ref) == 0; });
}

[[nodiscard]] bool at_opening(const membership_cold_view& input, record_ref ref, exact_xz point) {
    const auto* row = cold_value(cold_record(input.indexed(), ref, "MapHorizontalOpening"));
    const auto& opening = std::get<horizontal_opening>(row->value);
    const auto* surface = input.indexed().surface(opening.patch.surface_id);
    if (surface == nullptr) {
        space_refusal cause{refusal_reason::reference_missing};
        cause.detail.surface_id(opening.patch.surface_id);
        throw membership_cold_failure{membership_status::missing_geometry, cause};
    }
    lattice_cell cell;
    if (cell_under(surface->ground.frame, point, cell) != exact_status::ok)
        throw membership_cold_failure{membership_status::not_representable, {}};
    return patch_for_cell(surface->ground.id, cell) == opening.patch &&
           std::ranges::find(opening.slot_cells, slot_cell(cell.x, cell.z)) != opening.slot_cells.end();
}

record_ref witness_ref(const map_effective_view& view, const topology_record& record) {
    const auto found =
        std::ranges::find_if(view.records, [&](const auto& row) { return row.reference.id == record.id; });
    if (found == view.records.end())
        throw membership_cold_failure{membership_status::missing_geometry, {}};
    return found->reference;
}

} // namespace

std::string_view support_owner(const membership_cold_view& input, record_ref target) {
    const auto* record = cold_value(cold_record(input.indexed(), target, "MapSpaceDoc"));
    const auto index = input.spaces().find(record->id);
    if (index != no_space && input.spaces()[index].owner != no_space)
        return input.spaces()[input.spaces()[index].owner].record->id;
    std::vector<const topology_record*> scratch(input.spaces().spaces().size());
    const auto walked = space_chain(input.indexed(), *record, space_link::alias, scratch);
    if (const auto* failure = std::get_if<space_refusal>(&walked))
        throw membership_cold_failure{project_membership_refusal(*failure), *failure};
    return std::get<std::span<const topology_record* const>>(walked).back()->id;
}

reachable_support support_reachable(const fp::FpScope& fp, const membership_cold_view& input, std::string_view owner,
                                    std::span<const topology_record* const> footprints, exact_xz point) {
    reachable_support result{{owner, std::nullopt}};
    const auto& view = input.indexed();
    bool changed;
    do {
        changed = false;
        for (const auto* row : input.ordered()) {
            if (const auto* portal = std::get_if<cave_portal>(&row->value);
                portal != nullptr && cold_value(cold_portal_incident(fp, view, *portal, point))) {
                const auto from = support_owner(input, portal->from_space), to = support_owner(input, portal->to_space);
                const auto reference = witness_ref(view, *row);
                if (result.contains(from))
                    changed |= result.try_emplace(to, reference).second;
                if (result.contains(to))
                    changed |= result.try_emplace(from, reference).second;
            }
            const auto* link = std::get_if<vertical_link>(&row->value);
            if (link == nullptr)
                continue;
            const bool opening =
                std::ranges::any_of(link->openings, [&](record_ref ref) { return at_opening(input, ref, point); });
            if (!opening && !std::ranges::any_of(link->portals, [&](record_ref ref) {
                    const auto* portal = cold_value(cold_record(view, ref, "MapCavePortal"));
                    return cold_value(cold_portal_incident(fp, view, std::get<cave_portal>(portal->value), point));
                }))
                continue;
            const auto upper = support_owner(input, link->upper_space), lower = support_owner(input, link->lower_space);
            const bool incident = result.contains(upper) || result.contains(lower) ||
                                  std::ranges::any_of(footprints, [&](const topology_record* footprint) {
                                      const auto& domain = std::get<space_footprint>(footprint->value);
                                      return result.contains(support_owner(input, domain.space)) &&
                                             (contains_ref(link->openings, domain.lower.opening) ||
                                              contains_ref(link->openings, domain.upper.opening));
                                  });
            if (!incident)
                continue;
            const auto reference = witness_ref(view, *row);
            changed |= result.try_emplace(upper, reference).second;
            changed |= result.try_emplace(lower, reference).second;
        }
    } while (changed);
    return result;
}

bool one_support_seam_owner(const fp::FpScope& fp, const membership_cold_view& input,
                            std::span<const support_candidate> highest, exact_xz point) {
    std::vector<const surface_seam*> incident;
    const auto edge_matches = [&](const surface_edge_ref& edge) {
        const auto from = cold_value(cold_vertex(input.indexed(), edge.from));
        const auto to = cold_value(cold_vertex(input.indexed(), edge.to));
        return on_segment(fp, point, from, to);
    };
    for (const auto* record : input.ordered())
        if (const auto* seam = std::get_if<surface_seam>(&record->value);
            seam != nullptr && edge_matches(seam->first) && edge_matches(seam->second))
            incident.push_back(seam);
    std::vector<patch_key_view> joined{highest.front().face.patch};
    const auto has = [&](patch_key_view key) { return std::ranges::find(joined, key) != joined.end(); };
    bool changed;
    do {
        changed = false;
        for (const auto* seam : incident) {
            if (has(seam->first.patch) && !has(seam->second.patch)) {
                joined.push_back(seam->second.patch);
                changed = true;
            }
            if (has(seam->second.patch) && !has(seam->first.patch)) {
                joined.push_back(seam->first.patch);
                changed = true;
            }
        }
    } while (changed);
    return std::ranges::all_of(highest, [&](const auto& row) { return has(row.face.patch); });
}

} // namespace khaoz::worlddata::map
