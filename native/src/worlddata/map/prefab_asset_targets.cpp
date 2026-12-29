#include "prefab_asset_targets.hpp"

#include "map_write.hpp"
#include "prefab_implicit_children.hpp"

#include <algorithm>
#include <limits>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

std::size_t first_owner_split(std::string_view id, std::size_t after) noexcept {
    while (after != 0) {
        const auto split = id.rfind('/', after - 1);
        if (split == std::string_view::npos)
            break;
        if (blank(clamped_substr(id, split + 1, after - split - 1)))
            return after;
        after = split;
    }
    return 0;
}

} // namespace

void prefab_placed_child_sum::admit(std::string_view prefab, std::int64_t count) {
    constexpr auto maximum = std::numeric_limits<std::int64_t>::max();
    const auto total = count > maximum - total_ ? maximum : total_ + count;
    if (total > limit_)
        reject(refusal(reason::work_capacity_exceeded)
                   .operation("MapPrefabCapacity")
                   .budget("MaxChildren")
                   .field_path("$.prefabs.instances")
                   .asset_id(prefab)
                   .actual_count(total)
                   .limit(limit_));
    total_ = total;
}

std::int64_t require_implicit_children(const verified_assets& assets,
                                       std::span<const prefab_implicit_placement> placements,
                                       std::span<const prefab_local_materialization> suppressed,
                                       std::string_view prefab, std::int64_t limit) {
    using attachment_key = std::pair<std::string_view, std::string_view>;
    struct leaf_count {
        std::uint64_t total = 0;
        std::map<attachment_key, std::uint64_t> attachments;
    };
    const auto refuse = [&](std::int64_t count) {
        reject(refusal(reason::work_capacity_exceeded)
                   .operation("MapPrefabCapacity")
                   .budget("MaxChildren")
                   .field_path("$.children")
                   .asset_id(prefab)
                   .actual_count(count)
                   .limit(limit));
    };
    const auto add = [&](std::uint64_t count, std::uint64_t increment) {
        constexpr auto maximum = std::numeric_limits<std::int64_t>::max();
        if (increment > static_cast<std::uint64_t>(maximum) - count)
            refuse(maximum);
        return count + increment;
    };

    std::map<const support_payload*, std::uint64_t> supports;
    std::map<const asset_descriptor*, leaf_count> leaves;
    std::set<std::tuple<std::string_view, std::string_view, std::string_view>> omitted;
    for (const auto& row : suppressed)
        omitted.emplace(row.placement.id, row.kind, row.resource_id);
    const auto support_count = [&](std::string_view resource) -> std::uint64_t {
        const auto* support = assets.find_support(resource);
        if (!support)
            return 0;
        auto [entry, fresh] = supports.try_emplace(support);
        if (fresh) {
            auto count = add(0, support->surfaces.size());
            for (const auto& patch : support->patches)
                count = add(count, patch.data().records.size());
            entry->second = count;
        }
        return entry->second;
    };
    const auto leaf_counts = [&](const asset_descriptor& leaf) -> const leaf_count& {
        auto [entry, fresh] = leaves.try_emplace(&leaf);
        auto& amounts = entry->second;
        if (fresh) {
            const auto count = [&](std::string_view kind, std::string_view resource, std::uint64_t size) {
                amounts.total = add(amounts.total, size);
                if (!omitted.empty()) {
                    auto& attachment = amounts.attachments[{kind, resource}];
                    attachment = add(attachment, size);
                }
            };
            for (const auto& id : leaf.support_resource_ids)
                count("Support", id, support_count(id));
            for (const auto& id : leaf.light_resource_ids)
                count("Light", id, assets.find_light(id) != nullptr ? 1 : 0);
        }
        return amounts;
    };

    std::uint64_t total = 0;
    for (const auto& placement : placements) {
        const auto* leaf = assets.graph().find_asset(placement.asset);
        if (!leaf)
            continue;
        const auto& amounts = leaf_counts(*leaf);
        auto children = amounts.total;
        for (auto it = omitted.lower_bound({placement.placement, {}, {}});
             it != omitted.end() && std::get<0>(*it) == placement.placement; ++it) {
            const auto found = amounts.attachments.find({std::get<1>(*it), std::get<2>(*it)});
            if (found != amounts.attachments.end())
                children -= found->second;
        }
        total = add(total, children);
    }
    const auto count = static_cast<std::int64_t>(total);
    if (count > limit)
        refuse(count);
    return count;
}

bool prefab_asset_targets::key::operator<(const key& other) const noexcept {
    if (kind != other.kind)
        return kind < other.kind;
    return id.compare(other.id) < 0;
}

prefab_asset_targets::support_catalog::support_catalog(const support_payload& support)
    : patches(stable_row_order(std::span(support.patches),
                               [](const auto& a, const auto& b) { return key_compare(a.data().key, b.data().key); })) {
    const auto surfaces = stable_row_order(std::span(support.surfaces),
                                           [](const auto& a, const auto& b) { return ordinal_compare(a.id, b.id); });
    for (const auto* surface : surfaces)
        symbols.push_back({"Surface", surface->id, {}});
    for (const auto* patch : patches) {
        const auto records = stable_row_order(patch->data().records,
                                              [](const auto& a, const auto& b) { return ordinal_compare(a.id, b.id); });
        for (const auto* record : records)
            symbols.push_back({"Record", record->id, patch->data().key});
    }
}

bool prefab_asset_targets::support_catalog::has_patch(patch_key_view wanted) const noexcept {
    const auto found = std::lower_bound(patches.begin(), patches.end(), wanted, [](const auto* patch, auto value) {
        return key_compare(patch->data().key, value) < 0;
    });
    return found != patches.end() && (*found)->data().key == wanted;
}

prefab_asset_targets::prefab_asset_targets(const prefab_definition_index& definitions, const verified_assets* assets,
                                           std::span<const prefab_local_materialization> suppressed,
                                           prefab_owner_lookup_work* work)
    : definitions_(definitions), assets_(assets), materialized_(suppressed), work_(work),
      suppressed_(attachment_before{work}) {
    for (const auto& row : suppressed)
        suppressed_.emplace(row.placement.id, row.kind, row.resource_id);
    for (const auto& [id, child] : definitions) {
        if (std::holds_alternative<prefab_placement>(child->value))
            placements_.try_emplace(id.second, child);
        if (const auto* surface = std::get_if<prefab_surface_child>(&child->value))
            for (const auto& patch : surface->patches)
                if (patch.data().key.surface_id == id.second)
                    explicit_patches_.insert(patch.data().key);
    }
    for (const auto& row : placements_)
        prefixes_[row.first.size()].push_back(&row);
}

void prefab_asset_targets::add(key candidate, target entry) {
    if (!implicit_.try_emplace(candidate, entry).second && !conflict_)
        conflict_ = candidate;
}

void prefab_asset_targets::admit_implicit(std::string_view prefab, std::int64_t limit) {
    if (!assets_)
        return;
    std::vector<prefab_implicit_placement> placements;
    placements.reserve(placements_.size());
    for (const auto& [id, child] : placements_)
        placements.push_back({id, std::get<prefab_placement>(child->value).asset_id.value_or(std::string_view{})});
    (void)require_implicit_children(*assets_, placements, materialized_, prefab, limit);
    for (const auto& [id, child] : definitions_)
        add({id.first, {{id.second}}}, {nullptr, {id.first, id.second, {}}});
    std::vector<std::pair<std::string_view, const asset_descriptor*>> placed_leaves;
    placed_leaves.reserve(placements_.size());
    const auto& graph = assets_->graph();
    for (const auto& placement : placements) {
        const auto* leaf = graph.find_asset(placement.asset);
        if (!leaf)
            reject(refusal(reason::reference_missing).asset_id(placement.asset).subject_kind("asset"));
        placed_leaves.emplace_back(placement.placement, leaf);
        for (const auto& resource_id : leaf->support_resource_ids) {
            if (suppressed_.contains({placement.placement, "Support", resource_id}))
                continue;
            const auto* support = assets_->find_support(resource_id);
            if (!support)
                reject(typed_attachment_refusal(graph, resource_id, asset_resource_kind::surface));
            const auto& catalog = supports_.try_emplace(support, *support).first->second;
            for (const auto& symbol : catalog.symbols)
                add({symbol.kind, {{placement.placement, "/", resource_id, "/", symbol.id}}}, {&catalog, symbol});
        }
    }
    for (const auto& [id, leaf] : placed_leaves) {
        for (const auto& resource_id : leaf->light_resource_ids) {
            if (suppressed_.contains({id, "Light", resource_id}))
                continue;
            const auto* light = assets_->find_light(resource_id);
            if (!light)
                reject(typed_attachment_refusal(graph, resource_id, asset_resource_kind::light));
            add({"Light", {{id, "/", resource_id, "/", light->id}}}, {nullptr, {"Light", light->id, {}}});
        }
    }
    if (conflict_) {
        const auto id = conflict_->id.diagnostic();
        reject(refusal(reason::identity_duplicate)
                   .child_key_kind(conflict_->kind)
                   .child_key(id)
                   .child_kind(conflict_->kind)
                   .entity_id(id)
                   .subject_kind("implicit child"));
    }
}

const prefab_child* prefab_asset_targets::explicit_child(prefab_child_key query) const noexcept {
    const auto found = definitions_.find(definition_key(query));
    return found == definitions_.end() ? nullptr : found->second;
}

const prefab_child*
prefab_asset_targets::find_prefix(std::string_view prefix,
                                  std::span<const placement_index::value_type* const> rows) const noexcept {
    while (!rows.empty()) {
        const auto middle = rows.size() / 2;
        const auto& candidate = *rows[middle];
        if (work_)
            work_->prefix_bytes += prefix.size();
        const auto order = ordinal_compare(candidate.first, prefix);
        if (order == 0)
            return candidate.second;
        rows = order < 0 ? rows.subspan(middle + 1) : rows.first(middle);
    }
    return nullptr;
}

const prefab_child* prefab_asset_targets::owner(prefab_child_key query) const noexcept {
    if (prefixes_.empty() || (query.kind != "Surface" && query.kind != "Record" && query.kind != "Light"))
        return nullptr;
    const auto last = query.key.rfind('/');
    if (last == std::string_view::npos || blank(clamped_substr(query.key, last + 1, query.key.size() - last - 1)))
        return nullptr;
    // A blank component disqualifies shorter prefixes that would include it in their resource or local ID.
    const auto first = first_owner_split(query.key, last);
    const std::string_view kind = query.kind == "Light" ? "Light" : "Support";
    auto group = prefixes_.lower_bound(last);
    while (group != prefixes_.begin()) {
        --group;
        const auto split = group->first;
        if (split < first)
            break;
        if (query.key[split] != '/')
            continue;
        const auto prefix = clamped_substr(query.key, 0, split);
        const auto* candidate = find_prefix(prefix, group->second);
        if (candidate == nullptr)
            continue;
        const auto end = query.key.find('/', split + 1);
        const auto resource = clamped_substr(query.key, split + 1, end - split - 1);
        if (!suppressed_.contains({prefix, kind, resource}))
            return candidate;
    }
    return nullptr;
}

bool prefab_asset_targets::deferred(prefab_child_key query) const noexcept {
    return assets_ == nullptr && !explicit_child(query) && owner(query);
}

bool prefab_asset_targets::has(prefab_child_key query) const noexcept {
    return explicit_child(query) ||
           (assets_ ? implicit_.contains({query.kind, {{query.key}}}) : owner(query) != nullptr);
}

bool prefab_asset_targets::has_patch(patch_key_view patch) const noexcept {
    const prefab_child_key query{"Surface", patch.surface_id};
    if (const auto* child = explicit_child(query)) {
        const auto* surface = std::get_if<prefab_surface_child>(&child->value);
        if (!surface)
            return false;
        const auto found = explicit_patches_.find(patch);
        return found != explicit_patches_.end();
    }
    if (!assets_)
        return owner(query) != nullptr;
    const auto at = implicit_.find({"Surface", {{patch.surface_id}}});
    return at != implicit_.end() && at->second.support &&
           at->second.support->has_patch({at->second.symbol.id, patch.slot_x, patch.slot_z});
}

std::optional<prefab_transform> prefab_asset_targets::pose(prefab_child_key query) const noexcept {
    if (const auto* child = explicit_child(query))
        return child->local_transform;
    if (const auto* placement_child = owner(query)) {
        const auto* placement = std::get_if<prefab_placement>(&placement_child->value);
        if (placement)
            return prefab_transform{
                {placement->x, placement->y.value_or(0), placement->z}, placement->yaw, placement->scale};
    }
    return {};
}

prefab_slot_anchor prefab_asset_targets::anchor(std::string_view id, patch_key_view expected) const noexcept {
    if (const auto* child = explicit_child({"Record", id})) {
        if (const auto* record = std::get_if<prefab_record_child>(&child->value))
            return {record->anchor == expected, refusal_key(record->anchor)};
        return {};
    }
    const auto at = implicit_.find({"Record", {{id}}});
    if (at == implicit_.end())
        return {};
    const auto anchor = at->second.symbol.anchor;
    if (!anchor)
        return {};
    const auto& patch = *anchor;
    auto surface = at->first.id;
    surface.pieces.back() = patch.surface_id;
    refusal_key diagnostic{{patch.surface_id, patch.slot_x, patch.slot_z}};
    diagnostic.surface_id = surface.diagnostic();
    return {surface.compare({{expected.surface_id}}) == 0 && patch.slot_x == expected.slot_x &&
                patch.slot_z == expected.slot_z,
            diagnostic};
}

prefab_slot_targets prefab_asset_targets::slots() const noexcept {
    return {this,
            [](const void* c, prefab_child_key value) noexcept {
                return static_cast<const prefab_asset_targets*>(c)->has(value);
            },
            [](const void* c, patch_key_view patch) noexcept {
                return static_cast<const prefab_asset_targets*>(c)->has_patch(patch);
            },
            nullptr,
            [](const void* c, prefab_child_key value) noexcept {
                return static_cast<const prefab_asset_targets*>(c)->pose(value);
            },
            [](const void* c, prefab_child_key value) noexcept {
                return static_cast<const prefab_asset_targets*>(c)->deferred(value);
            },
            [](const void* c, std::string_view id, patch_key_view expected) noexcept {
                return static_cast<const prefab_asset_targets*>(c)->anchor(id, expected);
            }};
}

} // namespace khaoz::worlddata::map
