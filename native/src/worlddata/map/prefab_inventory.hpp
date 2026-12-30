#pragma once

#include "effective_authored.hpp"
#include "map_root.hpp"
#include "prefab_records.hpp"

namespace khaoz::worlddata::map {

class verified_assets;

struct prefab_expansion_work {
    std::int64_t instances = 0;
    std::int64_t children = 0;
    std::int64_t reference_edges = 0;
    std::int64_t patches = 0;
    std::int64_t records = 0;
    std::int64_t geometry_elements = 0;
    std::int64_t bindings = 0;
    std::int64_t overrides = 0;
    std::int64_t transfers = 0;
    std::int64_t payload_bytes = 0;
};

struct prefab_expansion_limits {
    prefab_expansion_work maximum{65536,    1048576, 262144,  1048576, 4194304,
                                  16777216, 2097152, 1048576, 1048576, 268435456};
};

struct prefab_inventory_placement {
    std::string_view id;
    std::string_view asset_id;
    bool support_binding = false;
};

struct prefab_inventory_input {
    const map_root& document;
    const verified_assets& assets;
    std::span<const prefab_inventory_placement> placements;
    std::optional<std::span<const effective_authored_patch>> patches{};
};

using prefab_inventory_result = std::variant<prefab_expansion_work, refusal>;
using prefab_inventory_number = std::variant<std::int64_t, refusal>;

/// Counts authored and retained work before any expansion is copied.
[[nodiscard]] prefab_inventory_result count_prefab_inventory(const prefab_inventory_input& input,
                                                             const prefab_expansion_limits& limits = {}) noexcept;
/// Checks the same signed capacity product used by preflight and callers that multiply work.
[[nodiscard]] prefab_inventory_number add_prefab_inventory_product(std::int64_t accumulated, std::int64_t items,
                                                                   std::int64_t copies) noexcept;
/// Counts the canonical bytes of one child using the prefab writer.
[[nodiscard]] prefab_inventory_number measure_prefab_child(const prefab_child& child) noexcept;

} // namespace khaoz::worlddata::map
