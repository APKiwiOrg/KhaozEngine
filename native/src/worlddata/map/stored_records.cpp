#include "stored_records.hpp"

#include "map_text.hpp"

#include <algorithm>

namespace khaoz::worlddata::map {

const topology_record* stored_records::find(const record_ref& reference) {
    auto at = names_.find(reference.anchor);
    if (at == names_.end()) {
        const auto* patch = patches_(reference.anchor);
        if (!patch)
            return nullptr;
        if (reserve_)
            reserve_(64U + sizeof(const topology_record*) * patch->records.size());
        std::vector<const topology_record*> names;
        names.reserve(patch->records.size());
        for (const auto& record : patch->records)
            names.push_back(&record);
        // A stable sort hides a failed allocation on Linux, so the place in the patch decides between equal names.
        std::ranges::sort(names, [](const topology_record* left, const topology_record* right) {
            const ordinal_less less;
            return less(left->id, right->id) || (!less(right->id, left->id) && left < right);
        });
        at = names_.try_emplace(patch->key, std::move(names)).first;
    }
    const auto found = std::ranges::lower_bound(at->second, reference.id, ordinal_less{}, &topology_record::id);
    return found != at->second.end() && (*found)->id == reference.id ? *found : nullptr;
}

} // namespace khaoz::worlddata::map
