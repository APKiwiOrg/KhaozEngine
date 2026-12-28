#include "prefab_child_set.hpp"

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

auto pieces(const local_child_id& row) noexcept {
    return row.resource.empty() ? std::array<std::string_view, 5>{row.local, {}, {}, {}, {}}
                                : std::array<std::string_view, 5>{row.placement, "/", row.resource, "/", row.local};
}

int compare_id(const local_child_id& left, const local_child_id& right) noexcept {
    const auto left_parts = pieces(left);
    const auto right_parts = pieces(right);
    auto a = left_parts.begin();
    auto b = right_parts.begin();
    std::string_view first;
    std::string_view second;
    for (;;) {
        while (first.empty() && a != left_parts.end())
            first = *a++;
        while (second.empty() && b != right_parts.end())
            second = *b++;
        if (first.empty() || second.empty())
            return first.empty() ? (second.empty() ? 0 : -1) : 1;
        const auto count = std::min(first.size(), second.size());
        const auto compared = clamped_substr(first, 0, count).compare(clamped_substr(second, 0, count));
        if (compared != 0)
            return compared;
        first.remove_prefix(count);
        second.remove_prefix(count);
    }
}

struct placement_asset {
    std::string_view placement;
    std::string_view asset;
};

struct implicit_leaf {
    std::string_view placement;
    std::string_view resource;
    const support_payload* support;
    const prefab_light* light;
};

using suppressed_edges = std::set<std::tuple<std::string_view, std::string_view, std::string_view>>;

[[noreturn]] void missing_typed(const asset_graph& assets, std::string_view id, bool support) {
    if (assets.find_resource(id))
        reject(refusal(reason::asset_typed_payload_opaque)
                   .resource_id(id)
                   .expected_schema(support ? support_schema : light_schema)
                   .subject_kind(support ? "support" : "light"));
    reject(refusal(reason::asset_payload_not_captured)
               .resource_id(id)
               .expected_resource_kind(
                   static_cast<std::uint8_t>(support ? asset_resource_kind::surface : asset_resource_kind::light)));
}

void locate_leaves(std::vector<implicit_leaf>& leaves, const verified_assets& assets,
                   std::span<const placement_asset> placements, const suppressed_edges& suppressed, bool support) {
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
                missing_typed(assets.graph(), resource, support);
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

std::vector<placement_asset> placement_assets(const definition_map& effective,
                                              std::span<const prefab_override> overrides) {
    std::map<std::string_view, std::string_view, ordinal_less> paths;
    for (const auto& [key, child] : effective)
        if (const auto* placement = std::get_if<prefab_placement>(&child->value))
            paths.emplace(key.second, placement->asset_id.value_or(std::string_view{}));
    for (const auto& row : overrides)
        if (const auto* value = std::get_if<prefab_placement_override>(&row.value); value && value->asset_id)
            if (const auto place = paths.find(row.child.key); place != paths.end())
                place->second = *value->asset_id;
    std::vector<placement_asset> result;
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

refusal_text local_child_id::diagnostic() const noexcept {
    std::array<char, refusal_text::capacity + 4> scratch{};
    std::size_t used = 0;
    for (const auto piece : pieces(*this)) {
        const auto count = std::min(piece.size(), scratch.size() - used);
        std::copy_n(piece.begin(), count, scratch.begin() + static_cast<std::ptrdiff_t>(used));
        used += count;
    }
    return std::string_view(scratch.data(), used);
}

bool local_child_before::operator()(const local_child_id& left, const local_child_id& right) const noexcept {
    return left.kind == right.kind ? compare_id(left, right) < 0 : left.kind < right.kind;
}

prefab_child_set compute_child_set(const prefab_asset& asset, const verified_assets& assets,
                                   std::span<const prefab_override> overrides) {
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
    for (const auto& entry : effective)
        result.live.insert({entry.first.first, entry.first.second});
    const auto placements = placement_assets(effective, overrides);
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
