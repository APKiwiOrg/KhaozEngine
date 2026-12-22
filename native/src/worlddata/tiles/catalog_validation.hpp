#pragma once

#include "catalog.hpp"

namespace khaoz::worlddata::tiles {

[[nodiscard]] bool add_material(catalog_data& data, catalog_material material, refusal_detail& refusal);
[[nodiscard]] bool add_archetype(catalog_data& data, catalog_archetype archetype, refusal_detail& refusal);
[[nodiscard]] bool validate_materials(const fp::FpScope& scope, const catalog_data& data, refusal_detail& refusal);

} // namespace khaoz::worlddata::tiles
