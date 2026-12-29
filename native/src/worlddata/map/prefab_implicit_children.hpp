#pragma once

#include <cstdint>
#include <span>
#include <string_view>

namespace khaoz::worlddata::map {

class verified_assets;
struct prefab_local_materialization;

struct prefab_implicit_placement {
    std::string_view placement;
    std::string_view asset;
};

/// Counts the implicit rows before a prefab materializes any of them.
[[nodiscard]] std::int64_t require_implicit_children(const verified_assets& assets,
                                                     std::span<const prefab_implicit_placement> placements,
                                                     std::span<const prefab_local_materialization> suppressed,
                                                     std::string_view prefab, std::int64_t limit);

} // namespace khaoz::worlddata::map
