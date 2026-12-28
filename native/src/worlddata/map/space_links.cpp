#include "space_links.hpp"

#include <optional>

namespace khaoz::worlddata::map {

space_refusal record_refusal(record_ref reference, space_lookup_record found, std::string_view expected_type) noexcept {
    space_refusal error{found.record == nullptr ? refusal_reason::patch_unavailable
                                                : refusal_reason::reference_kind_mismatch};
    error.detail.record_id(reference.id).patch(reference.anchor);
    error.patch_status = found.status;
    error.expected_record_type = expected_type;
    if (found.record != nullptr)
        error.detail.record_type(record_type_name(found.record->value));
    return error;
}

space_chain_result space_chain(const map_effective_view& view, const topology_record& start, space_link link,
                               std::size_t limit, space_walk& walk) {
    auto& rows = walk.rows;
    rows.clear();
    std::optional<space_refusal> stopped;
    for (const auto* current = &start; current != nullptr;) {
        rows.push_back(current);
        if (rows.size() > limit) {
            stopped.emplace(refusal_reason::work_capacity_exceeded);
            stopped->refinement_status = space_refinement_status::capacity_exceeded;
            break;
        }
        const auto& space = std::get<space_record>(current->value);
        const auto reference = link == space_link::alias ? space.alias_of : space.parent;
        current = nullptr;
        if (!reference)
            continue;
        const auto target = view.record(*reference);
        if (target.record != nullptr && std::holds_alternative<space_record>(target.record->value))
            current = target.record;
        else
            stopped = record_refusal(*reference, target, "MapSpaceDoc");
    }
    // A space that comes back is met before whatever stopped the walk behind it.
    walk.seen.build(rows.size(), [&](std::size_t a, std::size_t b) { return rows[a]->id.compare(rows[b]->id); });
    for (std::size_t i = 0; i < rows.size(); ++i)
        if (!walk.seen.fresh(i)) {
            space_refusal error{link == space_link::alias ? refusal_reason::space_alias_cycle
                                                          : refusal_reason::space_parent_cycle};
            error.space_id = rows[i]->id;
            return error;
        }
    if (stopped)
        return *stopped;
    return std::span<const topology_record* const>{rows};
}

} // namespace khaoz::worlddata::map
