#include "root_block.hpp"

#include "building_intent.hpp"
#include "foliage.hpp"
#include "prefab_set.hpp"
#include "resource_transforms.hpp"
#include "water_block.hpp"

#include <array>

namespace khaoz::worlddata::map {
namespace {

constexpr std::array<root_block_slot, 6> slots{{
    {"supportRecipe", "\"LegacyXzCallbackV1\"", &read_support_recipe},
    {"water", "", &read_water},
    {"prefabs", "", &read_prefab_set},
    {"buildingIntent", "", &read_building_intent},
    {"nativeResourceTransforms", "", &read_resource_transforms},
    {"foliage", "", &read_foliage},
}};

} // namespace

std::span<const root_block_slot> root_block_slots() noexcept { return slots; }

} // namespace khaoz::worlddata::map
