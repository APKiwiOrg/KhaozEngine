#pragma once

#include "refusal.hpp"

#include <cstdint>
#include <optional>
#include <span>
#include <string_view>

namespace khaoz::worlddata::map {

class map_root;

struct prefab_identity_record {
    std::string_view id;
    patch_key_view anchor;
};

struct prefab_identity_placement {
    std::string_view id;
    std::optional<std::int64_t> numeric_id;
};

/// Checks global owners, embedded patches, supplied index records and placements in that order.
[[nodiscard]] std::optional<refusal>
validate_prefab_identity(const map_root& root, std::span<const prefab_identity_placement> placements,
                         std::span<const prefab_identity_record> indexed_records = {}) noexcept;

} // namespace khaoz::worlddata::map
