#pragma once

#include "effective_product.hpp"
#include "prefab_inventory.hpp"

namespace khaoz::worlddata::map {

struct complete_map_expansion_options {
    prefab_expansion_limits prefab_limits;
    space_query_limits query_limits;
    bool partial = false;
};

struct complete_map_expansion {
    std::shared_ptr<const effective_product> product;
    std::string_view closure_hash;
    std::optional<std::string> source_fingerprint;
};

using complete_map_expansion_result =
    std::variant<complete_map_expansion, refusal, findings_refusal, paint_capacity_refusal>;

/// Expands one pinned document and retains its authored content with the effective product.
[[nodiscard]] complete_map_expansion_result
expand_map_document(map_lease lease, const std::shared_ptr<const verified_assets>& assets,
                    const complete_map_expansion_options& request = {}) noexcept;

} // namespace khaoz::worlddata::map
