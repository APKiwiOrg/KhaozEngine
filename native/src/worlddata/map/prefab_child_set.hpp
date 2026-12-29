#pragma once

#include "prefab_asset.hpp"
#include "verified_assets.hpp"

#include <set>

namespace khaoz::worlddata::map {
class prefab_placed_child_sum;
}

namespace khaoz::worlddata::map::prefab_document {

struct local_child_id {
    std::string_view kind;
    std::string_view local;
    std::string_view placement = {};
    std::string_view resource = {};

    [[nodiscard]] refusal_text diagnostic() const noexcept;
};

struct local_child_before {
    [[nodiscard]] bool operator()(const local_child_id& left, const local_child_id& right) const noexcept;
};

struct prefab_child_set {
    std::vector<prefab_child_key> known;
    std::vector<local_child_id> implicit;
    std::set<local_child_id, local_child_before> live;
};

/// Resolves live binding identities without constructing implicit child payloads.
[[nodiscard]] prefab_child_set
compute_child_set(const prefab_asset& asset, const verified_assets& assets, std::span<const prefab_override> overrides,
                  std::int64_t maximum_implicit_children = prefab_wire::limits{}.children,
                  prefab_placed_child_sum* placed_sum = nullptr);
void require_live_bindings(const prefab_instance& instance, const prefab_child_set& targets);

} // namespace khaoz::worlddata::map::prefab_document
