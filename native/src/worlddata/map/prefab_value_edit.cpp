#include "prefab_reference_edit.hpp"

#include "patch_storage.hpp"
#include "prefab_walk_record.hpp"
#include "water_block.hpp"

namespace khaoz::worlddata::map {
namespace {

using prefab_walk_detail::walk;

std::optional<std::string_view> own(const walk& visit, std::optional<std::string_view> value) {
    return value ? std::optional(visit.own(*value)) : std::nullopt;
}

prefab_reference own(const walk& visit, prefab_reference value) {
    return {visit.own(value.scope), visit.own(value.kind), visit.own(value.id)};
}

struct value_editor {
    walk visit;

    prefab_child_value operator()(prefab_placement value) const {
        if (value.support_binding)
            walk_binding(visit, *value.support_binding);
        value.id = visit.own(value.id);
        value.kind = visit.own(value.kind);
        value.asset_id = own(visit, value.asset_id);
        value.display_name = own(visit, value.display_name);
        for (auto& tag : value.tags)
            tag = visit.own(tag);
        return value;
    }

    prefab_child_value operator()(prefab_marker value) const {
        if (value.support_binding)
            walk_binding(visit, *value.support_binding);
        value.id = visit.own(value.id);
        value.name = visit.own(value.name);
        value.role = visit.own(value.role);
        value.height_mode = own(visit, value.height_mode);
        value.archetype_id = own(visit, value.archetype_id);
        for (auto& tag : value.tags)
            tag = visit.own(tag);
        return value;
    }

    prefab_child_value operator()(const prefab_surface_child& value) const {
        prefab_surface_child mapped{walk_surface(visit, prefab_path("/surface"), value.surface), {}};
        mapped.patches.reserve(value.patches.size());
        prefab_walk_detail::ordered(std::span(value.patches), prefab_path{}, "/patches",
                                    prefab_walk_detail::patch_order, [&](prefab_path item, const surface_patch& row) {
                                        mapped.patches.push_back(
                                            retain_remapped_patch(walk_patch(visit, item, row.data())));
                                    });
        const auto less = [](const auto& left, const auto& right) {
            return prefab_walk_detail::patch_order(left, right) < 0;
        };
        if (!std::ranges::is_sorted(mapped.patches, less)) {
            auto order =
                stable_row_order(std::span<const surface_patch>(mapped.patches), prefab_walk_detail::patch_order);
            std::vector<surface_patch> sorted;
            sorted.reserve(order.size());
            for (const auto* row : order) {
                const auto index = static_cast<std::size_t>(row - mapped.patches.data());
                sorted.push_back(std::move(mapped.patches[index]));
            }
            mapped.patches = std::move(sorted);
        }
        return mapped;
    }

    prefab_child_value operator()(const prefab_record_child& value) const {
        const auto anchor = visit.key(prefab_path{}, "/anchor", value.anchor);
        const auto record = visit.record(prefab_path("/value"), value.envelope.data().records.front());
        return prefab_record_child{retain_remapped_record(record, visit.edit->memory), anchor};
    }

    prefab_child_value operator()(std::string_view value) const { return visit.own(value); }

    prefab_child_value operator()(const prefab_medium_child& value) const {
        const auto& water = static_cast<const water_block&>(*value.water);
        auto media = visit.edit->memory.allocate<water_medium>(water.media().size());
        std::ranges::transform(water.media(), media.begin(), [&](water_medium row) {
            row.key = visit.own(row.key);
            return row;
        });
        return prefab_medium_child{water_block::retain_views(media, {})};
    }

    prefab_child_value operator()(const prefab_water_child& value) const {
        const auto& water = static_cast<const water_block&>(*value.water);
        auto bodies = visit.edit->memory.allocate<water_body>(water.bodies().size());
        std::ranges::transform(water.bodies(), bodies.begin(),
                               [&](water_body body) { return walk_water(visit, body); });
        return prefab_water_child{water_block::retain_views({}, bodies)};
    }

    prefab_child_value operator()(prefab_light value) const {
        value.id = visit.own(value.id);
        if (value.owner)
            value.owner = own(visit, *value.owner);
        if (value.shadow_exclusion)
            value.shadow_exclusion->kind = visit.own(value.shadow_exclusion->kind);
        return value;
    }

    prefab_child_value operator()(prefab_roof_link value) const {
        value.id = visit.own(value.id);
        value.roof = own(visit, value.roof);
        for (auto& room : value.rooms)
            room = own(visit, room);
        for (auto& group : value.groups)
            group = own(visit, group);
        return value;
    }

    prefab_child_value operator()(prefab_roof_group value) const {
        value.id = visit.own(value.id);
        for (auto& room : value.rooms)
            room = own(visit, room);
        return value;
    }
};

} // namespace

surface_patch retain_remapped_patch(surface_patch_view view) { return patch_storage::retain_view(view); }

surface_patch retain_remapped_record(topology_record record, prefab_remap_storage& memory) {
    constexpr patch_key_view key{"prefab-codec", 0, 0};
    static constexpr std::array<std::int32_t, 4> heights{};
    static constexpr std::array<surface_cell, 1> cells{};
    static constexpr std::array<std::uint64_t, 1> presence{};
    auto records = memory.allocate<topology_record>(1);
    records.front() = record;
    return retain_remapped_patch({key, {0, 0, 1, 1}, heights, cells, presence, {}, {}, records});
}

prefab_child_value rewrite_prefab_value(const prefab_child_value& value, prefab_reference_edit& edit) {
    return std::visit(value_editor{walk{{}, &edit}}, value);
}

void set_remapped_definition(prefab_child_value& value, std::string_view id, prefab_remap_storage& memory) {
    std::visit(
        [&]<typename T>(T& row) {
            if constexpr (std::is_same_v<T, prefab_surface_child>) {
                row.surface.id = id;
            } else if constexpr (std::is_same_v<T, prefab_record_child>) {
                auto record = row.envelope.data().records.front();
                record.id = id;
                row.envelope = retain_remapped_record(record, memory);
            } else if constexpr (std::is_same_v<T, prefab_medium_child>) {
                const auto& source = static_cast<const water_block&>(*row.water);
                auto media = memory.allocate<water_medium>(1);
                media.front() = source.media().front();
                media.front().key = id;
                row.water = water_block::retain_views(media, {});
            } else if constexpr (std::is_same_v<T, prefab_water_child>) {
                const auto& source = static_cast<const water_block&>(*row.water);
                auto bodies = memory.allocate<water_body>(1);
                bodies.front() = source.bodies().front();
                bodies.front().id = id;
                row.water = water_block::retain_views({}, bodies);
            } else if constexpr (requires { row.id; }) {
                row.id = id;
            }
        },
        value);
}

} // namespace khaoz::worlddata::map
