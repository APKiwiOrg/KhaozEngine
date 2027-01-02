#include "prefab_asset_rules.hpp"
#include "prefab_asset_admission.hpp"

#include "annotation_rules.hpp"
#include "prefab_asset_targets.hpp"
#include "prefab_materialization.hpp"
#include "prefab_reuse.hpp"
#include "refusal_error.hpp"
#include "room_rings.hpp"
#include "water_block.hpp"

#include <set>
#include <stdexcept>

namespace khaoz::worlddata::map {

namespace {

using reason = refusal_reason;

std::optional<refusal> missing_annotation(const prefab_child& child, const prefab_asset_targets& targets) noexcept {
    struct context {
        prefab_child_key child;
        const prefab_asset_targets& targets;
        std::optional<refusal> first;
    } state{child.key, targets, {}};
    walk_prefab_annotations(child, {&state, [](void* pointer, const prefab_reference& reference) noexcept {
                                        auto& current = *static_cast<context*>(pointer);
                                        if (!current.first && reference.scope == "Local" &&
                                            !current.targets.has({reference.kind, reference.id})) {
                                            current.first.emplace(reason::reference_missing);
                                            current.first->child_key_kind(current.child.kind)
                                                .child_key(current.child.key)
                                                .child_kind(reference.kind)
                                                .entity_id(reference.id)
                                                .subject_kind("local annotation target");
                                        }
                                    }});
    return std::move(state.first);
}

void require_roofs(const prefab_asset& asset, const prefab_definition_index& definitions) {
    std::set<std::tuple<std::string_view, std::string_view, std::string_view>> roofs;
    for (std::size_t i = 0; i < asset.roofs.size(); ++i) {
        const auto& roof = asset.roofs[i];
        if (!roofs.emplace(roof.scope, roof.kind, roof.id).second)
            reject(refusal(reason::identity_duplicate)
                       .reference_scope(roof.scope == "World" ? 1 : 0)
                       .child_kind(roof.kind)
                       .entity_id(roof.id)
                       .subject_kind("roof inventory")
                       .index(static_cast<std::int32_t>(i)));
    }
    for (const auto& roof : asset.roofs) {
        if (const auto error = validate_roof_reference(roof))
            reject(*error);
        if (roof.scope == "Local" && !definitions.contains({roof.kind, roof.id}))
            reject(refusal(reason::reference_missing)
                       .entity_id(roof.id)
                       .child_kind(roof.kind)
                       .subject_kind("roof placement"));
    }
}

std::optional<prefab_child_refusal> validate_asset(const prefab_asset& asset, const verified_assets* assets,
                                                   std::span<const prefab_local_materialization> suppressed,
                                                   bool checked_structure, std::int64_t maximum_implicit_children,
                                                   const prefab_reuse* reuse = nullptr, bool history = false) noexcept {
    try {
        if (asset.payload_version != 1)
            return refusal(reason::schema_payload_version_unsupported)
                .field_path("$.payloadVersion")
                .actual_version(asset.payload_version)
                .supported_versions(1)
                .asset_id(asset.id);
        if (blank(asset.id))
            return refusal(reason::schema_value_required).field_path("$.id").entity_id(asset.id);
        const auto capacity = prefab_wire::limits{}.children;
        if (asset.children.size() > static_cast<std::size_t>(capacity))
            return refusal(reason::work_capacity_exceeded)
                .field_path("$.children")
                .operation("MapPrefabCapacity")
                .budget("children")
                .actual_count(static_cast<std::int64_t>(asset.children.size()))
                .limit(capacity)
                .asset_id(asset.id);
        const auto definitions = index_prefab_definitions(asset.children);
        prefab_asset_targets targets(definitions, assets, suppressed);
        targets.admit_implicit(asset.id, maximum_implicit_children);
        const auto view = targets.slots();
        for (const auto& child : asset.children) {
            if (!checked_structure && (!reuse || !reuse->find(child.key))) {
                if (reuse && reuse->work)
                    ++reuse->work->verdicts_checked;
                if (auto error = validate_prefab_child(child))
                    return error;
                if (auto error = validate_prefab_slot_targets(child))
                    return std::move(*error);
            }
            const bool record = std::holds_alternative<prefab_record_child>(child.value);
            if (auto error =
                    validate_prefab_slots(child, view, record ? std::optional(child.local_transform) : std::nullopt))
                return std::move(*error);
            if (record) {
                const auto anchor =
                    std::ranges::find(child.references, "/anchor/surfaceId", &prefab_reference_slot::path);
                if (anchor != child.references.end() && anchor->target.scope != "Local")
                    return refusal(reason::prefab_local_anchor_invalid)
                        .child_key_kind(child.key.kind)
                        .child_key(child.key.key)
                        .record_id(child.key.key)
                        .field_path("$.anchor.surfaceId");
            }
            if (auto error = missing_annotation(child, targets))
                return std::move(*error);
        }
        if (!checked_structure) {
            if (!history) {
                if (auto parted = parted_room_ring(asset.children))
                    return std::move(*parted);
            }
            require_roofs(asset, definitions);
            if (auto error = validate_materialization_structure(asset, reuse))
                return std::move(*error);
            require_prefab_asset_form(asset, reuse);
        }
        return {};
    } catch (refusal_error& error) {
        return std::move(error.detail);
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(reason::out_of_memory);
    } catch (const std::bad_variant_access&) {
        return refusal(reason::operation_kind_unsupported);
    }
}

} // namespace

std::optional<prefab_child_refusal>
validate_prefab_asset(const prefab_asset& asset, const verified_assets* assets,
                      std::optional<std::span<const prefab_local_materialization>> suppressed) noexcept {
    return validate_prefab_asset(asset, assets, suppressed, nullptr);
}

std::optional<prefab_child_refusal>
validate_prefab_asset(const prefab_asset& asset, const verified_assets* assets,
                      std::optional<std::span<const prefab_local_materialization>> suppressed,
                      const prefab_reuse* reuse, bool history) noexcept {
    if (assets && assets->owns(asset) &&
        (!suppressed || (suppressed->size() == asset.materialized_attachments.size() &&
                         (suppressed->empty() || suppressed->data() == asset.materialized_attachments.data()))))
        return {};
    return validate_asset(asset, assets, suppressed.value_or(asset.materialized_attachments), false,
                          prefab_wire::limits{}.children, reuse, history);
}

std::optional<prefab_child_refusal>
prefab_admission::validate_bound_asset(const prefab_asset& asset, const verified_assets& assets,
                                       std::int64_t maximum_implicit_children) noexcept {
    return validate_asset(asset, &assets, asset.materialized_attachments, true, maximum_implicit_children);
}

std::optional<refusal> validate_leaf_resources(std::span<const prefab_child> children, const verified_assets& assets,
                                               std::optional<std::span<const std::string>> dependencies) noexcept {
    return validate_leaf_resources(children, assets, dependencies, nullptr);
}

std::optional<refusal> validate_leaf_resources(std::span<const prefab_child> children, const verified_assets& assets,
                                               std::optional<std::span<const std::string>> dependencies,
                                               const prefab_reuse* reuse) noexcept {
    try {
        std::set<std::string_view, std::less<>> declared;
        std::set<std::string_view, std::less<>> seen_leaves;
        std::set<std::string_view, std::less<>> seen_materials;
        if (dependencies)
            declared.insert(dependencies->begin(), dependencies->end());
        const auto require_edge = [&](std::string_view id) {
            if (dependencies && !declared.contains(id))
                reject(refusal(reason::reference_missing).resource_id(id).subject_kind("prefab dependency"));
        };
        for (const auto& child : children) {
            if (reuse && !dependencies && reuse->find(child.key))
                continue;
            if (const auto* placement = std::get_if<prefab_placement>(&child.value)) {
                const auto id = placement->asset_id.value_or(std::string_view{});
                if (!seen_leaves.insert(id).second)
                    continue;
                const auto* leaf = assets.graph().find_asset(id);
                if (!leaf)
                    return refusal(reason::reference_missing).asset_id(id).subject_kind("asset");
                leaf->for_each_reference(
                    [&](std::string_view resource_id, asset_resource_kind) { require_edge(resource_id); });
            } else if (const auto* water = std::get_if<prefab_water_child>(&child.value)) {
                const auto& block = static_cast<const water_block&>(*water->water);
                const auto id = block.bodies().front().render_material;
                if (!seen_materials.insert(id).second)
                    continue;
                const auto* resource = assets.graph().find_resource(id);
                if (!resource)
                    return refusal(reason::reference_missing).resource_id(id).subject_kind("resource");
                const auto kind = resource->declaration().kind;
                if (kind != asset_resource_kind::material)
                    return refusal(reason::reference_kind_mismatch)
                        .resource_id(id)
                        .expected_resource_kind(static_cast<std::uint8_t>(asset_resource_kind::material))
                        .actual_resource_kind(static_cast<std::uint8_t>(kind))
                        .child_key_kind(child.key.kind)
                        .child_key(child.key.key);
                require_edge(id);
            }
        }
        return {};
    } catch (refusal_error& error) {
        return std::move(error.detail);
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(reason::out_of_memory);
    }
}

} // namespace khaoz::worlddata::map
