#include "folder_plants.hpp"

#include "folder_scene_loads.hpp"

namespace khaoz::worlddata::map {

foliage_floor_window folder_plants::floors_for(const fp::FpScope& scope, const foliage::layer& layer,
                                               foliage::coord chunk) const {
    return loads_.settled([&](folder_scene_rows&) { return loads_.plants().floors_for(scope, layer, chunk); });
}

std::vector<scene_dependency_key> folder_plants::owners_for(const fp::FpScope& scope, const foliage::layer& layer,
                                                            membership_rect rectangle,
                                                            const foliage_owner_queries* queries) const {
    return loads_.settled(
        [&](folder_scene_rows&) { return loads_.plants().owners_for(scope, layer, rectangle, queries); });
}

std::optional<space_scope> folder_plants::seat_for(const fp::FpScope& scope, const foliage::layer& layer,
                                                   scene_dependency_key owner, space_query_limits limits) const {
    return loads_.settled([&](folder_scene_rows&) { return loads_.plants().seat_for(scope, layer, owner, limits); });
}

const foliage::layer* folder_plants::described(const foliage::layer& layer,
                                               const foliage_owner_queries& queries) const {
    return loads_.settled([&](folder_scene_rows&) {
        return row_answer<const foliage::layer*>(&loads_.plants().described(layer, queries));
    });
}

} // namespace khaoz::worlddata::map
