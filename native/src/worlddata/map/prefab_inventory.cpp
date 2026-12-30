#include "prefab_inventory.hpp"

#include "building_intent.hpp"
#include "ground_surface.hpp"
#include "map_write.hpp"
#include "prefab_inventory_assets.hpp"
#include "prefab_set.hpp"

#include <map>
#include <new>
#include <stdexcept>
#include <type_traits>

namespace khaoz::worlddata::map {
namespace {

using inventory::length;

struct document_inventory {
    explicit document_inventory(const prefab_inventory_input& input, const prefab_expansion_limits& limits)
        : count(limits, input.document.id()), assets(input.assets, count) {}

    inventory::counter count;
    inventory::inventory_assets assets;
    inventory::suppressions standalone;

    void child(const prefab_child& value, const inventory::suppressions& excluded, bool expand_resources) {
        count.add(count.work.children, 1);
        count.text(value.key.key);
        count.add(count.work.reference_edges, length(value.references));
        count.check();
        std::visit(
            [&]<typename T>(const T& row) {
                if constexpr (std::is_same_v<T, prefab_surface_child>) {
                    count.add(count.work.reference_edges,
                              (row.surface.indoor_span ? 2 : 0) + row.surface.paint_target_surface_id.has_value());
                    for (const auto& patch : row.patches)
                        count.patch(patch, row.surface.presence_policy == "LegacyTileWorld");
                } else if constexpr (std::is_same_v<T, prefab_record_child>) {
                    count.record(row.envelope.data().records.front(), false);
                } else if constexpr (std::is_same_v<T, prefab_placement>) {
                    for (const auto tag : row.tags)
                        count.text(tag);
                    if (expand_resources)
                        assets.placement(
                            {row.id, row.asset_id.value_or(std::string_view{}), row.support_binding.has_value()},
                            excluded, false);
                    else {
                        if (row.asset_id)
                            count.text(*row.asset_id);
                        count.add(count.work.reference_edges, 1 + row.support_binding.has_value());
                    }
                } else if constexpr (std::is_same_v<T, prefab_water_child>) {
                    const auto& block = static_cast<const water_block&>(*row.water);
                    count.domain(block.bodies().front().domain, false);
                } else if constexpr (std::is_same_v<T, prefab_light>) {
                    count.add(count.work.reference_edges, row.owner.has_value());
                    count.add(count.work.geometry_elements, 1);
                } else if constexpr (std::is_same_v<T, prefab_marker>) {
                    count.add(count.work.geometry_elements, 1);
                } else if constexpr (std::is_same_v<T, prefab_roof_link>) {
                    count.add(count.work.reference_edges, 1 + length(row.rooms) + length(row.groups));
                } else if constexpr (std::is_same_v<T, prefab_roof_group>) {
                    count.add(count.work.reference_edges, length(row.rooms));
                }
            },
            value.value);
        count.check();
    }

    void retained_override(const prefab_override& value, const inventory::inventoried_prefab* base) {
        const auto* metadata = std::get_if<prefab_placement_override>(&value.value);
        count.text(value.child.key);
        if (metadata != nullptr) {
            if (metadata->asset_id)
                count.text(*metadata->asset_id);
            if (metadata->tags)
                for (const auto tag : *metadata->tags)
                    count.text(tag);
        }
        count.add(count.work.overrides, 1);
        count.add(count.work.reference_edges, 1);
        count.check();
        const auto& excluded = base != nullptr ? base->suppressed : standalone;
        if (const auto* replace = std::get_if<prefab_replace_override>(&value.value))
            child(*replace->value, excluded, base != nullptr);
        if (const auto* add = std::get_if<prefab_add_override>(&value.value))
            child(*add->value, excluded, base != nullptr);
        if (base != nullptr && metadata != nullptr && metadata->asset_id)
            assets.placement({value.child.key, *metadata->asset_id, false}, excluded, false);
    }

    void instance(const prefab_instance& row) {
        count.text(row.id);
        count.text(row.resource_id);
        count.text(row.resource_sha256);
        for (const auto& binding : row.bindings.entries) {
            count.text(binding.child.key);
            count.text(binding.world_id);
        }
        count.add(count.work.bindings, length(row.bindings.entries));
        count.add(count.work.reference_edges, row.parent_space ? 3 : 1);
        count.check();
        auto* base = assets.retained(row);
        if (base != nullptr)
            count.cached(base->measured, [&] {
                const auto& file = *base->asset;
                for (const auto& value : file.children)
                    child(value, base->suppressed, true);
                count.add(count.work.reference_edges, length(file.roofs));
                for (const auto& attachment : file.materialized_attachments) {
                    count.add(count.work.transfers, 1 + length(attachment.children));
                    count.add(count.work.reference_edges, 2 + length(attachment.children));
                    count.check();
                }
            });
        for (const auto& value : row.overrides) {
            for (const auto* retained = &value; retained != nullptr;) {
                retained_override(*retained, base);
                const auto* remove = std::get_if<prefab_remove_override>(&retained->value);
                retained = remove == nullptr ? nullptr : remove->previous.get();
            }
        }
    }

    void prefabs(const prefab_set_records& set) {
        count.work.instances = length(set.instances);
        count.add(count.work.transfers, length(set.transfers) + length(set.attachments));
        count.check();
        for (const auto& transfer : set.transfers) {
            count.add(count.work.bindings, 1);
            count.add(count.work.reference_edges, 1);
            count.text(transfer.instance_id);
            count.text(transfer.binding.world_id);
            count.text(transfer.binding.child.key);
            count.check();
        }
        for (const auto& row : set.attachments) {
            count.add(count.work.transfers, length(row.children));
            count.add(count.work.reference_edges, 1 + 2 * length(row.children));
            count.check();
        }
        for (const auto& row : set.instances)
            instance(row);
    }

    void intent(const building_intent_records& value) {
        const auto annotations = length(value.lights) + length(value.markers);
        count.product(count.work.children,
                      annotations + length(value.roof_links) + length(value.roof_groups) + length(value.storeys));
        count.product(count.work.geometry_elements, annotations);
        count.product(count.work.reference_edges, length(value.roofs));
        for (const auto& light : value.lights) {
            count.product(count.work.reference_edges, light.owner.has_value());
            count.text(light.id);
        }
        for (const auto& marker : value.markers) {
            count.text(marker.id);
            count.text(marker.name);
            for (const auto tag : marker.tags)
                count.text(tag);
        }
        for (const auto& link : value.roof_links)
            count.product(count.work.reference_edges, 1 + length(link.rooms) + length(link.groups));
        for (const auto& group : value.roof_groups)
            count.product(count.work.reference_edges, length(group.rooms));
    }

    void authored(const prefab_inventory_input& input, const prefab_set_records* set) {
        const auto& document = input.document;
        std::map<std::string_view, bool> legacy;
        for (const auto& surface : document.surfaces()) {
            count.product(count.work.children, 1);
            count.add(count.work.reference_edges,
                      (surface.indoor_span ? 2 : 0) + surface.paint_target_surface_id.has_value());
            count.check();
            if (surface.id)
                legacy.try_emplace(*surface.id, surface.presence_policy ==
                                                    static_cast<std::int64_t>(presence_policy::legacy_tile_world));
        }
        const auto add_patch = [&](const surface_patch& patch) {
            const auto key = patch.data().key;
            count.product(count.work.children, length(patch.data().records));
            const auto policy = legacy.find(key.surface_id);
            if (policy == legacy.end())
                reject(refusal(refusal_reason::reference_missing).surface_id(key.surface_id).patch(key));
            count.patch(patch, policy->second, true);
        };
        if (input.patches) {
            for (const auto& row : *input.patches)
                add_patch(*row.patch);
        } else {
            const auto sorted = stable_row_order(document.patches(), [](const auto& a, const auto& b) {
                return key_compare(a.data().key, b.data().key);
            });
            for (const auto* patch : sorted)
                add_patch(*patch);
        }
        if (set != nullptr && !input.placements.empty())
            for (const auto& attachment : set->attachments)
                standalone.add({attachment.placement_id, attachment.kind, attachment.resource_id});
        for (const auto& placement : input.placements) {
            count.product(count.work.children, 1);
            assets.placement(placement, standalone, true);
        }
    }

    void water(const water_block& value) {
        count.product(count.work.children, length(value.bodies()) + length(value.media()));
        for (const auto& body : value.bodies()) {
            count.domain(body.domain, true);
            count.product(count.work.reference_edges, 2 * length(body.covers) + 2);
        }
    }
};

} // namespace

prefab_inventory_result count_prefab_inventory(const prefab_inventory_input& input,
                                               const prefab_expansion_limits& limits) noexcept {
    try {
        document_inventory inventory(input, limits);
        auto& count = inventory.count;
        const auto& graph = input.assets.graph();
        for (std::size_t index = 0; index < graph.resource_count(); ++index) {
            const auto& resource = graph.resource_at(index);
            count.add(count.work.payload_bytes, static_cast<std::int64_t>(resource.byte_count()));
            count.add(count.work.reference_edges, length(resource.declaration().dependencies));
            count.check();
        }
        const auto* block = input.document.prefabs();
        const auto* set = block == nullptr ? nullptr : &block->data();
        inventory.authored(input, set);
        if (set != nullptr)
            inventory.prefabs(*set);
        if (const auto* intent = input.document.building_intent())
            inventory.intent(intent->data());
        if (const auto* water = input.document.water())
            inventory.water(*water);
        count.check();
        return count.work;
    } catch (const refusal_error& error) {
        return error.detail;
    } catch (const std::bad_alloc&) {
        return refusal(refusal_reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(refusal_reason::out_of_memory);
    } catch (const std::bad_variant_access&) {
        return refusal(refusal_reason::schema_malformed);
    }
}

prefab_inventory_number add_prefab_inventory_product(std::int64_t accumulated, std::int64_t items,
                                                     std::int64_t copies) noexcept {
    if (accumulated < 0 || items < 0 || copies < 0)
        return refusal(refusal_reason::authored_value_mismatch).operation("AddProduct").field_path("items");
    if (copies != 0 && items > (inventory::count_maximum - accumulated) / copies)
        return inventory::overflow("AddProduct");
    return accumulated + items * copies;
}

} // namespace khaoz::worlddata::map
