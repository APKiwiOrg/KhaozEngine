#pragma once

#include "building_intent.hpp"
#include "effective_authored.hpp"
#include "prefab_records.hpp"

namespace khaoz::worlddata::map::prefab_document {

void check_prism_storeys(std::span<const surface_patch> patches, const building_intent_records* intent,
                         const prefab_set_records* set);
void check_prism_storeys(std::span<const effective_authored_patch> patches, const building_intent_records* intent,
                         const prefab_set_records* set);

} // namespace khaoz::worlddata::map::prefab_document
