#pragma once

#include "water_domain.hpp"
#include "water_occupied.hpp"

namespace khaoz::worlddata::map {

[[nodiscard]] std::string_view water_space_owner(const map_effective_view& view, const topology_record& space);
[[nodiscard]] membership_boundary_identity water_occupied_boundary(water_occupied_storage& storage,
                                                                   const map_effective_view& view,
                                                                   std::string_view owner, std::string_view role);

struct water_space_relation {
    std::string_view ancestor;
    std::string_view child;
};

[[nodiscard]] bool water_space_ancestor(const map_effective_view& view, water_space_relation relation);
[[nodiscard]] water_domain_shape prepare_water_prism_domain(const fp::FpScope& scope, const map_effective_view& view,
                                                            const topology_record& record);

void prepare_water_rooms(const fp::FpScope& scope, const map_effective_view& view, water_occupied_storage& storage,
                         water_occupied_collector& raw, std::span<const topology_record* const> prisms,
                         water_pair_budget& pairs);

[[nodiscard]] std::vector<water_occupied_part>
finish_water_partitions(const map_effective_view& view, water_occupied_storage& storage,
                        const water_occupied_collector& raw, const space_refinement_limits& limits,
                        const membership_rect& area, water_pair_budget& pairs);

} // namespace khaoz::worlddata::map
