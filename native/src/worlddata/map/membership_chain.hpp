#pragma once

#include "membership_demands.hpp"

#include <span>

namespace khaoz::worlddata::map {

/// The present patch that a chain names and its incident cells, including both sides of a cell edge.
struct membership_chain_demand {
    std::optional<std::size_t> read;
    cell_mask cells;
};

using membership_chain_demand_result = std::variant<membership_chain_demand, membership_prepare_failure>;

[[nodiscard]] membership_chain_demand_result membership_chain_cells(const map_effective_view& view,
                                                                    const boundary_chain& chain,
                                                                    std::span<const chain_vertex> vertices) noexcept;

[[nodiscard]] bool portal_uses_prism(const cave_portal& portal,
                                     std::span<const topology_record* const> records) noexcept;

} // namespace khaoz::worlddata::map
