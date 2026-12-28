#include "effective_authored.hpp"

#include "building_intent.hpp"
#include "map_tile_content.hpp"
#include "prefab_set.hpp"

namespace khaoz::worlddata::map {
namespace {

template <typename Row, typename Range>
void default_to(std::optional<std::span<const Row>>& selected, const Range& rows) noexcept {
    if (!selected)
        selected = std::span<const Row>(rows);
}

} // namespace

effective_authored_rows effective_root_defaults(const map_root& root, effective_authored_rows input) noexcept {
    const auto* set = root.prefabs();
    const auto* intent = root.building_intent();
    const auto* poses = root.resource_transforms();
    const auto* water = root.water();
    if (!input.instances)
        input.instances.emplace(set ? std::span(set->data().instances) : std::span<const prefab_instance>{});
    default_to(input.transfers, set ? std::span(set->data().transfers) : std::span<const prefab_binding_transfer>{});
    default_to(input.attachments,
               set ? std::span(set->data().attachments) : std::span<const prefab_attachment_transfer>{});
    default_to(input.transforms, poses ? poses->rows() : std::span<const standalone_transform>{});
    default_to(input.roofs, intent ? std::span(intent->data().roofs) : std::span<const prefab_reference>{});
    default_to(input.roof_links, intent ? std::span(intent->data().roof_links) : std::span<const prefab_roof_link>{});
    default_to(input.roof_groups,
               intent ? std::span(intent->data().roof_groups) : std::span<const prefab_roof_group>{});
    default_to(input.lights, intent ? std::span(intent->data().lights) : std::span<const prefab_light>{});
    default_to(input.markers, intent ? std::span(intent->data().markers) : std::span<const prefab_marker>{});
    default_to(input.storeys, intent ? std::span(intent->data().storeys) : std::span<const prefab_storey>{});
    default_to(input.water_media, water ? water->media() : std::span<const water_medium>{});
    default_to(input.water_bodies, water ? water->bodies() : std::span<const water_body>{});
    default_to(input.geometry.surfaces, root.surfaces());
    return input;
}

prefab_placement effective_placement(const map_tile_lists& lists, const map_tile_placement& item) {
    prefab_placement value{lists.view(item.id).value_or(std::string_view{}),
                           lists.view(item.kind).value_or(std::string_view{}),
                           item.x,
                           item.z,
                           item.y,
                           item.yaw,
                           item.scale,
                           {},
                           {},
                           item.numeric_id,
                           lists.view(item.asset_id),
                           lists.view(item.display_name)};
    if (item.tags)
        for (const auto& tag : *item.tags)
            value.tags.push_back(lists.view(tag).value_or(std::string_view{}));
    const auto placed_on = item.support_binding;
    if (placed_on) {
        const auto& binding = *placed_on;
        value.support_binding = prefab_placement_binding{binding.kind == 0 ? "Surface" : "Space",
                                                         lists.view(binding.surface_id),
                                                         lists.view(binding.space_id),
                                                         binding.reference_y,
                                                         binding.search_below,
                                                         binding.search_above};
    }
    return value;
}

} // namespace khaoz::worlddata::map
