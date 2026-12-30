#include "effective_product.hpp"

#include "map_text.hpp"

namespace khaoz::worlddata::map {

map_effective_view effective_product::bind_building_intent(map_effective_view view) const noexcept {
    view.building = {context_->source().storeys, roof_.roof_ids, group_ids_, links_};
    return view;
}

void effective_product::prepare_membership_and_plants() {
    group_ids_.reserve(roof_.compact_groups.size());
    links_.reserve(roof_.compact_links.size());
    for (const auto& group : roof_.compact_groups)
        group_ids_.push_back(group.id);
    for (const auto& link : roof_.compact_links)
        links_.push_back({link.roof, link.groups.select(roof_.reference_ids), link.above_y});
    for (const auto& set : paint_)
        for (const auto& region : set.regions) {
            auto& polygon = plant_polygons_.emplace_back();
            polygon.reserve(region.polygon.size());
            for (const auto& point : region.polygon)
                polygon.push_back({point.x, point.z});
            plant_paint_.push_back({set.target,
                                    {set.target, region.slot_x, region.slot_z},
                                    region.primitive,
                                    region.parent,
                                    region.child,
                                    0,
                                    region.material,
                                    polygon});
        }
}

plant_blocker effective_product::plant_blocker_for(const effective_resolved_placement& placement) const noexcept {
    const auto& pose = placement.presentation;
    const auto selected =
        std::ranges::lower_bound(seating_.supports, placement.id, ordinal_less{}, &effective_placement_support::id);
    std::string_view seat;
    if (selected != seating_.supports.end() && selected->id == placement.id)
        if (const auto& face = selected->answer.result.face; face)
            seat = face->owner;
    return {placement.asset.value_or(std::string_view{}),
            placement.tags,
            {{pose.position.x, pose.position.y, pose.position.z, pose.yaw_radians, pose.scale},
             seat,
             plant_status::complete}};
}

} // namespace khaoz::worlddata::map
