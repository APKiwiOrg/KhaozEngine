#pragma once

#include "effective_product.hpp"
#include "prefab_inventory.hpp"

namespace khaoz::worlddata::map {

struct complete_map_expansion_options {
    prefab_expansion_limits prefab_limits;
    space_query_limits query_limits;
    bool partial = false;
    bool source_fingerprint = true;
    /// Keeps every effective child beside the product.
    bool keep_enumeration = false;
};

struct complete_map_expansion {
    std::shared_ptr<const effective_product> product;
    std::string_view closure_hash;
    std::optional<std::string> source_fingerprint;
    std::shared_ptr<const effective_enumeration> enumeration{};
};

using complete_map_expansion_result =
    std::variant<complete_map_expansion, refusal, findings_refusal, paint_capacity_refusal>;

struct map_expansion_input;

/// What an expansion of this content will hold. It throws refusal_error for more than the limits.
[[nodiscard]] prefab_expansion_work count_map_expansion(std::shared_ptr<const map_expansion_input> input,
                                                        const std::shared_ptr<const verified_assets>& assets,
                                                        const prefab_expansion_limits& limits);

/// Expands content that the caller has put together, with tiles and patches of its own beside the root.
[[nodiscard]] complete_map_expansion_result expand_map_input(std::shared_ptr<const map_expansion_input> input,
                                                             const std::shared_ptr<const verified_assets>& assets,
                                                             const complete_map_expansion_options& request) noexcept;

/// Expands one pinned document and retains its authored content with the effective product.
[[nodiscard]] complete_map_expansion_result
expand_map_document(map_lease lease, const std::shared_ptr<const verified_assets>& assets,
                    const complete_map_expansion_options& request = {}) noexcept;

} // namespace khaoz::worlddata::map
