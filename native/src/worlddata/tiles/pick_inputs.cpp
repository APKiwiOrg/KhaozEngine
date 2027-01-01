#include "pick_inputs.hpp"

#include <algorithm>
#include <string_view>
#include <utility>

namespace khaoz::worlddata::tiles {

const khaoz_tiles_pick_region* scene_pick_inputs::region(region_coord key) const noexcept {
    const auto region_key = [](const khaoz_tiles_pick_region& region) {
        return std::pair{region.key.rx, region.key.rz};
    };
    const std::pair target{key.rx, key.rz};
    const auto found = std::ranges::lower_bound(regions, target, {}, region_key);
    return found != regions.end() && region_key(*found) == target ? &*found : nullptr;
}

bool scene_pick_inputs::cuts(const text_ref& archetype) const {
    if (cut == nullptr || cut_archetypes.empty())
        return false;
    const auto matches = [&](std::u16string_view units) {
        return std::ranges::any_of(cut_archetypes, [&](khaoz_tiles_pick_text_range range) {
            return std::ranges::equal(cut_units.subspan(range.first_unit, range.unit_count), units);
        });
    };
    if (const auto* units = archetype.units())
        return matches(*units);
    const auto translated = ordinal_key(archetype);
    return translated && matches(*translated);
}

} // namespace khaoz::worlddata::tiles
