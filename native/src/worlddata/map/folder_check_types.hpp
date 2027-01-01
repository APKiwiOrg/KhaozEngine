#pragma once

#include "folder_check_facts.hpp"
#include "foliage.hpp"
#include "prefab_records.hpp"
#include "surface_patch.hpp"
#include "water_block.hpp"

namespace khaoz::worlddata::map::check {

/// The values of a typed row, member by member. No writer has a part in it. Its own name and what has a fact of its own
/// are left out.
[[nodiscard]] fact_values values_of(const prefab_instance& row);
[[nodiscard]] fact_values values_of(const prefab_binding_transfer& row);
[[nodiscard]] fact_values values_of(const prefab_roof_link& row);
[[nodiscard]] fact_values values_of(const prefab_roof_group& row);
[[nodiscard]] fact_values values_of(const prefab_light& row);
[[nodiscard]] fact_values values_of(const prefab_marker& row);
[[nodiscard]] fact_values values_of(const prefab_reference& row);
[[nodiscard]] fact_values values_of(const prefab_storey& row);
[[nodiscard]] fact_values values_of(const effective_transform& pose);
[[nodiscard]] fact_values values_of(const surface_patch_view& patch);
[[nodiscard]] fact_values values_of(const topology_record& row);
[[nodiscard]] fact_values values_of(const water_medium& row);
[[nodiscard]] fact_values values_of(const water_body& row);
[[nodiscard]] fact_values values_of(const foliage::layer& row);
[[nodiscard]] fact_values values_of(const foliage::mask& row);
[[nodiscard]] fact_values values_of(const foliage::owner_support& row);

} // namespace khaoz::worlddata::map::check
