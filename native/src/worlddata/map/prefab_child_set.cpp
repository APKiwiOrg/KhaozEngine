#include "prefab_child_set.hpp"
#include "prefab_child_name.hpp"
#include "prefab_implicit_children.hpp"

#include "map_write.hpp"
#include "prefab_document_values.hpp"

#include <array>
#include <iterator>
#include <map>
#include <tuple>

namespace khaoz::worlddata::map::prefab_document {
namespace {

using definition_id = std::pair<std::string_view, std::string_view>;
using definition_map = std::map<definition_id, const prefab_child*>;

prefab_child_name child_name(const local_child_id& row) noexcept {
    if (row.resource.empty())
        return {{row.local}};
    return {{row.placement, "/", row.resource, "/", row.local}};
}

struct implicit_leaf {
    std::string_view placement;
    std::string_view resource;
    const support_payload* support;
    const prefab_light* light;
};

using suppressed_edges = std::set<std::tuple<std::string_view, std::string_view, std::string_view>>;

void locate_leaves(std::vector<implicit_leaf>& leaves, const verified_assets& assets,
                   std::span<const prefab_implicit_placement> placements, const suppressed_edges& suppressed,
                   bool support) {
    for (const auto& row : placements) {
        const auto* leaf = assets.graph().find_asset(row.asset);
        if (leaf == nullptr)
            reject(refusal(reason::reference_missing).asset_id(row.asset).subject_kind("asset"));
        const auto& list = support ? leaf->support_resource_ids : leaf->light_resource_ids;
        for (const auto& resource : list) {
            if (suppressed.contains({row.placement, support ? "Support" : "Light", resource}))
                continue;
            const auto* surface = support ? assets.find_support(resource) : nullptr;
            const auto* light = support ? nullptr : assets.find_light(resource);
            if (surface == nullptr && light == nullptr)
                reject(typed_attachment_refusal(assets.graph(), resource,
                                                support ? asset_resource_kind::surface : asset_resource_kind::light));
            leaves.push_back({row.placement, resource, surface, light});
        }
    }
}

std::vector<prefab_child_key> support_definitions(const support_payload& support) {
    std::vector<prefab_child_key> definitions;
    auto count = support.surfaces.size();
    for (const auto& patch : support.patches)
        count += patch.data().records.size();
    definitions.reserve(count);
    const auto surfaces = stable_row_order(std::span(support.surfaces),
                                           [](const auto& a, const auto& b) { return ordinal_compare(a.id, b.id); });
    for (const auto* surface : surfaces)
        definitions.push_back({"Surface", surface->id});
    const auto patches = stable_row_order(std::span(support.patches), [](const auto& a, const auto& b) {
        return key_compare(a.data().key, b.data().key);
    });
    for (const auto* patch : patches) {
        const auto records = stable_row_order(patch->data().records,
                                              [](const auto& a, const auto& b) { return ordinal_compare(a.id, b.id); });
        for (const auto* record : records)
            definitions.push_back({"Record", record->id});
    }
    return definitions;
}

void add_implicit(prefab_child_set& result, const std::set<local_child_id, local_child_before>& known,
                  local_child_id child) {
    if (known.contains(child) || !result.live.insert(child).second) {
        const auto key = child.diagnostic();
        auto error = refusal(reason::identity_duplicate).child_kind(child.kind).subject_kind("implicit child");
        error.child_key_kind(child.kind).child_key(key).entity_id(key);
        reject(error);
    }
    result.implicit.push_back(child);
}

std::vector<prefab_implicit_placement> placement_assets(const definition_map& effective,
                                                        std::span<const prefab_override> overrides) {
    std::map<std::string_view, std::string_view, ordinal_less> paths;
    for (const auto& [key, child] : effective)
        if (const auto* placement = std::get_if<prefab_placement>(&child->value))
            paths.emplace(key.second, placement->asset_id.value_or(std::string_view{}));
    for (const auto& row : overrides)
        if (const auto* value = std::get_if<prefab_placement_override>(&row.value); value && value->asset_id)
            if (const auto place = paths.find(row.child.key); place != paths.end())
                place->second = *value->asset_id;
    std::vector<prefab_implicit_placement> result;
    result.reserve(paths.size());
    for (const auto& [place, asset] : paths)
        result.push_back({place, asset});
    return result;
}

[[noreturn]] void binding_missing(const prefab_instance& instance, std::string_view kind, refusal_text key) {
    reject(refusal(reason::reference_missing)
               .instance_id(instance.id)
               .child_key_kind(kind)
               .child_key(key)
               .subject_kind("prefab binding"));
}

} // namespace

refusal_text local_child_id::diagnostic() const noexcept { return child_name(*this).diagnostic(); }

bool local_child_before::operator()(const local_child_id& left, const local_child_id& right) const noexcept {
    return left.kind == right.kind ? child_name(left).compare(child_name(right)) < 0 : left.kind < right.kind;
}

prefab_child_set compute_child_set(const prefab_asset& asset, const verified_assets& assets,
                                   std::span<const prefab_override> overrides, std::int64_t maximum_implicit_children,
                                   prefab_placed_child_sum* placed_sum) {
    prefab_child_set result;
    definition_map effective;
    std::set<local_child_id, local_child_before> declared;
    const auto remember = [&](prefab_child_key key) {
        if (declared.insert({key.kind, key.key}).second)
            result.known.push_back(key);
    };
    for (const auto& child : asset.children) {
        remember(child.key);
        effective.emplace(child_pair(child.key), &child);
    }
    for (const auto& row : overrides) {
        if (std::holds_alternative<prefab_add_override>(row.value))
            remember(row.child);
        else if (const auto* remove = std::get_if<prefab_remove_override>(&row.value);
                 remove && remove->previous && std::holds_alternative<prefab_add_override>(remove->previous->value))
            remember(remove->previous->child);
    }
    for (const auto& row : overrides) {
        const auto key = child_pair(row.child);
        if (std::holds_alternative<prefab_remove_override>(row.value))
            effective.erase(key);
        else if (const auto* replace = std::get_if<prefab_replace_override>(&row.value)) {
            if (const auto item = effective.find(key); item != effective.end())
                item->second = replace->value.get();
        } else if (const auto* add = std::get_if<prefab_add_override>(&row.value)) {
            effective[key] = add->value.get();
        }
    }
    const auto placements = placement_assets(effective, overrides);
    const auto implicit_count = require_implicit_children(assets, placements, asset.materialized_attachments, asset.id,
                                                          maximum_implicit_children);
    if (placed_sum != nullptr)
        placed_sum->admit(asset.id, implicit_count);
    for (const auto& entry : effective)
        result.live.insert({entry.first.first, entry.first.second});
    suppressed_edges suppressed;
    if (!placements.empty())
        for (const auto& row : asset.materialized_attachments)
            suppressed.emplace(row.placement.id, row.kind, row.resource_id);
    std::vector<implicit_leaf> leaves;
    // Both batches borrow their resources before C# tests any resulting key for a collision.
    locate_leaves(leaves, assets, placements, suppressed, true);
    locate_leaves(leaves, assets, placements, suppressed, false);
    std::map<const support_payload*, std::vector<prefab_child_key>> definitions;
    for (const auto& leaf : leaves) {
        if (leaf.support != nullptr) {
            auto [entry, fresh] = definitions.try_emplace(leaf.support);
            if (fresh)
                entry->second = support_definitions(*leaf.support);
            for (const auto& child : entry->second)
                add_implicit(result, declared, {child.kind, child.key, leaf.placement, leaf.resource});
        } else {
            add_implicit(result, declared, {"Light", leaf.light->id, leaf.placement, leaf.resource});
        }
    }
    return result;
}

void require_live_bindings(const prefab_instance& instance, const prefab_child_set& targets) {
    std::set<local_child_id, local_child_before> bindings;
    for (const auto& row : instance.bindings.entries)
        bindings.insert({row.child.kind, row.child.key});
    for (const auto& key : targets.known)
        if (!bindings.contains({key.kind, key.key}))
            binding_missing(instance, key.kind, key.key);
    for (const auto& key : targets.implicit)
        if (!bindings.contains(key))
            binding_missing(instance, key.kind, key.diagnostic());
    for (const auto& row : instance.bindings.entries)
        if (row.removed == targets.live.contains({row.child.kind, row.child.key})) {
            auto error = refusal(reason::authored_ownership_mismatch)
                             .instance_id(instance.id)
                             .world_id(row.world_id)
                             .subject_kind("prefab binding liveness");
            reject(child_subject(error, row.child));
        }
}

} // namespace khaoz::worlddata::map::prefab_document
