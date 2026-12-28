#include "prefab_asset_targets.hpp"

#include "map_write.hpp"

#include <algorithm>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

refusal unavailable(const asset_graph& graph, std::string_view id, asset_resource_kind kind) noexcept {
    if (!graph.find_resource(id))
        return refusal(reason::asset_payload_not_captured)
            .resource_id(id)
            .expected_resource_kind(static_cast<std::uint8_t>(kind));
    const bool support = kind == asset_resource_kind::surface;
    return refusal(reason::asset_typed_payload_opaque)
        .resource_id(id)
        .expected_schema(support ? support_schema : light_schema)
        .subject_kind(support ? "support" : "light");
}

} // namespace

int prefab_asset_targets::name::compare(const name& other) const noexcept {
    auto a = pieces.begin();
    auto b = other.pieces.begin();
    std::string_view left;
    std::string_view right;
    for (;;) {
        while (left.empty() && a != pieces.end())
            left = *a++;
        while (right.empty() && b != other.pieces.end())
            right = *b++;
        if (left.empty() || right.empty())
            return left.empty() ? (right.empty() ? 0 : -1) : 1;
        const auto extent = std::min(left.size(), right.size());
        auto left_prefix = left;
        auto right_prefix = right;
        left_prefix.remove_suffix(left.size() - extent);
        right_prefix.remove_suffix(right.size() - extent);
        if (const auto order = left_prefix.compare(right_prefix); order != 0)
            return order;
        left.remove_prefix(extent);
        right.remove_prefix(extent);
    }
}

refusal_text prefab_asset_targets::name::diagnostic() const noexcept {
    std::array<char, refusal_text::capacity + 1> text{};
    std::size_t used = 0;
    for (const auto piece : pieces) {
        const auto count = std::min(text.size() - used, piece.size());
        if (count != 0)
            std::copy_n(piece.begin(), count, text.begin() + static_cast<std::ptrdiff_t>(used));
        used += count;
    }
    return std::string_view(text.data(), used);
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
                                           std::span<const prefab_local_materialization> suppressed)
    : definitions_(definitions), assets_(assets) {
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
}

void prefab_asset_targets::add(key candidate, target entry) {
    if (!implicit_.try_emplace(candidate, entry).second && !conflict_)
        conflict_ = candidate;
}

void prefab_asset_targets::admit_implicit() {
    if (!assets_)
        return;
    for (const auto& [id, child] : definitions_)
        add({id.first, {{id.second}}}, {nullptr, {id.first, id.second, {}}});
    std::vector<std::pair<std::string_view, const asset_descriptor*>> placed_leaves;
    placed_leaves.reserve(placements_.size());
    const auto& graph = assets_->graph();
    for (const auto& [id, child] : placements_) {
        const auto asset_id = std::get<prefab_placement>(child->value).asset_id.value_or(std::string_view{});
        const auto* leaf = graph.find_asset(asset_id);
        if (!leaf)
            reject(refusal(reason::reference_missing).asset_id(asset_id).subject_kind("asset"));
        placed_leaves.emplace_back(id, leaf);
        for (const auto& resource_id : leaf->support_resource_ids) {
            if (suppressed_.contains({id, "Support", resource_id}))
                continue;
            const auto* support = assets_->find_support(resource_id);
            if (!support)
                reject(unavailable(graph, resource_id, asset_resource_kind::surface));
            const auto& catalog = supports_.try_emplace(support, *support).first->second;
            for (const auto& symbol : catalog.symbols)
                add({symbol.kind, {{id, "/", resource_id, "/", symbol.id}}}, {&catalog, symbol});
        }
    }
    for (const auto& [id, leaf] : placed_leaves) {
        for (const auto& resource_id : leaf->light_resource_ids) {
            if (suppressed_.contains({id, "Light", resource_id}))
                continue;
            const auto* light = assets_->find_light(resource_id);
            if (!light)
                reject(unavailable(graph, resource_id, asset_resource_kind::light));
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

const prefab_child* prefab_asset_targets::owner(prefab_child_key query) const noexcept {
    if (query.kind != "Surface" && query.kind != "Record" && query.kind != "Light")
        return nullptr;
    const std::string_view kind = query.kind == "Light" ? "Light" : "Support";
    auto next = query.key.rfind('/');
    if (next == std::string_view::npos)
        return nullptr;
    auto tail = query.key;
    tail.remove_prefix(next + 1);
    if (blank(tail))
        return nullptr;
    while (next > 0) {
        const auto split = query.key.rfind('/', next - 1);
        if (split == std::string_view::npos)
            return nullptr;
        auto resource = query.key;
        resource.remove_suffix(query.key.size() - next);
        resource.remove_prefix(split + 1);
        if (blank(resource))
            return nullptr;
        auto prefix = query.key;
        prefix.remove_suffix(query.key.size() - split);
        if (const auto at = placements_.find(prefix);
            at != placements_.end() && !suppressed_.contains({prefix, kind, resource}))
            return at->second;
        next = split;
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
