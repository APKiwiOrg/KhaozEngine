#include "space_links.hpp"

#include <algorithm>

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
                               std::span<const topology_record*> scratch) noexcept {
    const auto* current = &start;
    std::size_t count = 0;
    while (true) {
        if (std::ranges::any_of(scratch.first(count),
                                [&](const topology_record* seen) { return seen->id == current->id; })) {
            space_refusal error{link == space_link::alias ? refusal_reason::space_alias_cycle
                                                          : refusal_reason::space_parent_cycle};
            error.space_id = current->id;
            return error;
        }
        if (count == scratch.size()) {
            space_refusal error{refusal_reason::work_capacity_exceeded};
            error.refinement_status = space_refinement_status::capacity_exceeded;
            return error;
        }
        scratch[count++] = current;
        const auto& space = (*std::get_if<space_record>(&current->value));
        const auto reference = link == space_link::alias ? space.alias_of : space.parent;
        if (!reference)
            return std::span<const topology_record* const>{scratch.first(count)};
        const auto target = view.record(*reference);
        if (target.record == nullptr || !std::holds_alternative<space_record>(target.record->value))
            return record_refusal(*reference, target, "MapSpaceDoc");
        current = target.record;
    }
}

} // namespace khaoz::worlddata::map
