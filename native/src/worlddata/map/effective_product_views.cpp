#include "effective_product.hpp"

#include "map_text.hpp"

namespace khaoz::worlddata::map {

map_effective_view effective_product::bind_building_intent(map_effective_view view) const noexcept {
    view.building = {context_->source().storeys, roof_ids_, group_ids_, links_};
    return view;
}

void effective_product::prepare_membership_and_plants() {
    for (const auto& roof : roof_.roofs)
        roof_ids_.push_back(roof.id);
    for (const auto& group : roof_.groups)
        group_ids_.push_back(group.id);
    for (const auto& link : roof_.links) {
        auto& groups = link_groups_.emplace_back();
        for (const auto& group : link.groups)
            groups.push_back(group.id);
        links_.push_back({link.roof.id, groups, link.above_y});
    }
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
    for (const auto& placement : seating_.placements) {
        const auto& pose = placement.presentation;
        const auto selected =
            std::ranges::lower_bound(seating_.supports, placement.id, ordinal_less{}, &effective_placement_support::id);
        std::string_view seat;
        if (selected != seating_.supports.end() && selected->id == placement.id)
            if (const auto& face = selected->answer.result.face; face)
                seat = face->owner;
        plant_blockers_.push_back({placement.asset.value_or(std::string_view{}),
                                   placement.tags,
                                   {{pose.position.x, pose.position.y, pose.position.z, pose.yaw_radians, pose.scale},
                                    seat,
                                    plant_status::complete}});
    }
}

} // namespace khaoz::worlddata::map
