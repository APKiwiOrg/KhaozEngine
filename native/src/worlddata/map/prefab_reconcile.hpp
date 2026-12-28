#pragma once

#include "prefab_asset.hpp"

#include <map>
#include <set>

namespace khaoz::worlddata::map::prefab_document {

using definition_id = std::pair<std::string_view, std::string_view>;

/// Borrowed geometry stays backed by the source asset and authored override rows during validation.
struct reconciled_prefab {
    prefab_asset effective;
    std::set<definition_id> removed;
    std::map<definition_id, std::string> source_digests;
    std::map<definition_id, std::string> effective_digests;
};

[[nodiscard]] prefab_asset ordered_prefab(const prefab_asset& asset);
[[nodiscard]] reconciled_prefab reconcile(prefab_asset original, std::span<const prefab_override> overrides);
[[nodiscard]] prefab_asset live_prefab(const reconciled_prefab& reconciled);

/// Applies retained Add, Replace and placement intent to the reconciled definitions.
void replay_retained(reconciled_prefab& reconciled, std::span<const prefab_override> overrides);

} // namespace khaoz::worlddata::map::prefab_document
