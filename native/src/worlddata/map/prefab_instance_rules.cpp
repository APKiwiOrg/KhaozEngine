#include "prefab_instance_rules.hpp"

#include "prefab_asset_rules.hpp"
#include "prefab_document_values.hpp"
#include "prefab_materialization.hpp"
#include "prefab_remap.hpp"

namespace khaoz::worlddata::map::prefab_document {
namespace {

void check_asset(const prefab_asset& asset, const verified_assets& assets,
                 std::optional<std::span<const prefab_local_materialization>> suppressed = {},
                 const prefab_reuse* reuse = nullptr, bool history = false) {
    if (auto error = validate_prefab_asset(asset, &assets, suppressed, reuse, history)) {
        if (const auto* first = std::get_if<refusal>(&*error))
            reject(*first);
        throw collected_refusal(std::get<findings_refusal>(std::move(*error)));
    }
}

void check_materializations(const prefab_asset& asset, const verified_assets& assets,
                            const prefab_reuse* reuse = nullptr) {
    if (const auto error = validate_prefab_materializations(asset, assets, reuse))
        reject(*error);
}

bool parent_required(const prefab_child& child) {
    if (const auto* record = std::get_if<prefab_record_child>(&child.value))
        if (std::holds_alternative<space_record>(record->envelope.data().records.front().value))
            return true;
    return std::holds_alternative<prefab_water_child>(child.value) ||
           std::ranges::any_of(child.references, [](const auto& slot) { return slot.target.id == "$parent"; });
}

void require_parent(const prefab_instance& instance, bool required) {
    if (required && !instance.parent_space)
        reject(refusal(reason::schema_value_required).instance_id(instance.id).field_path("$.parentSpace"));
    if (instance.parent_space) {
        require_text(instance.parent_space->id);
        require_text(instance.parent_space->anchor.surface_id);
    }
}

void check_targets(const prefab_asset& source, const prefab_instance& instance) {
    std::set<definition_id> known;
    for (const auto& child : source.children)
        known.insert(child_pair(child.key));
    const auto register_add = [&](const prefab_override& value) {
        if (std::holds_alternative<prefab_add_override>(value.value) && !known.insert(child_pair(value.child)).second) {
            auto error = refusal(reason::prefab_added_child_exists).instance_id(instance.id);
            reject(child_subject(error, value.child));
        }
    };
    for (const auto& row : instance.overrides) {
        register_add(row);
        if (const auto* remove = std::get_if<prefab_remove_override>(&row.value); remove && remove->previous)
            register_add(*remove->previous);
    }
    for (const auto& row : instance.overrides)
        if (!known.contains(child_pair(row.child))) {
            auto error = refusal(reason::reference_missing).instance_id(instance.id).subject_kind("override target");
            reject(child_subject(error, row.child));
        }
}

void check_replacement_assets(const prefab_instance& instance, const asset_graph& graph) {
    const auto check = [&](const prefab_override& row) {
        if (const auto* placement = std::get_if<prefab_placement_override>(&row.value);
            placement && placement->asset_id && graph.find_asset(*placement->asset_id) == nullptr)
            reject(refusal(reason::reference_missing).asset_id(*placement->asset_id).subject_kind("asset"));
    };
    for (const auto& row : instance.overrides) {
        check(row);
        if (const auto* remove = std::get_if<prefab_remove_override>(&row.value); remove && remove->previous)
            check(*remove->previous);
    }
}

void check_retained(prefab_asset& retained, const prefab_asset& original, const verified_assets& assets,
                    const prefab_reuse* reuse = nullptr) {
    retained.materialized_attachments.clear();
    check_asset(retained, assets, std::span(original.materialized_attachments), reuse, true);
    if (const auto error = validate_leaf_resources(retained.children, assets, {}, reuse))
        reject(*error);
}

struct marker_label {
    std::string_view world;
    std::string_view name;
};

using active_bindings = std::map<definition_id, std::string_view>;

std::optional<std::string_view> find_active(const void* context, prefab_child_key key) noexcept {
    const auto& bindings = *static_cast<const active_bindings*>(context);
    const auto entry = bindings.find(child_pair(key));
    if (entry == bindings.end())
        return {};
    return entry->second;
}

marker_label world_marker(const prefab_child& child, const prefab_instance& instance, const active_bindings& bindings) {
    const auto owner = find_active(&bindings, child.key);
    if (!child.references.empty() || !owner) {
        const auto remapped = remap_prefab_child(child, {&bindings, find_active}, instance.parent_space);
        if (const auto* error = std::get_if<refusal>(&remapped))
            reject(*error);
    }
    return {owner.value_or(std::string_view{}), std::get<prefab_marker>(child.value).name};
}

template <typename Key>
void marker_collisions(std::span<const marker_label> markers, std::vector<refusal>& findings, Key key, bool id) {
    std::map<std::string_view, std::vector<std::string_view>, ordinal_less> grouped;
    for (const auto& marker : markers)
        grouped[marker.*key].push_back(marker.world);
    for (auto& [name, rows] : grouped) {
        if (rows.size() < 2)
            continue;
        std::ranges::sort(rows, ordinal_less{});
        auto ids = std::make_shared<const std::vector<std::string>>(rows.begin(), rows.end());
        auto error = refusal(id ? reason::identity_duplicate : reason::marker_name_duplicate)
                         .marker_ids(ids)
                         .subject_kind("marker");
        if (id)
            error.marker_id(name).entity_id(name);
        else
            error.marker_name(name);
        if (error.reason == reason::out_of_memory)
            reject(error);
        findings.push_back(std::move(error));
    }
}

} // namespace

instance_rules::base_rules& instance_rules::base(const prefab_instance& instance) {
    const auto* resource = assets_.graph().find_resource(instance.resource_id);
    if (resource == nullptr)
        reject(refusal(reason::reference_missing).resource_id(instance.resource_id).subject_kind("resource"));
    const auto& row = resource->declaration();
    const bool prefab = row.kind == asset_resource_kind::prefab;
    if (!prefab || row.reference.sha256 != instance.resource_sha256)
        reject(refusal(prefab ? reason::prefab_asset_pin_mismatch : reason::reference_kind_mismatch)
                   .instance_id(instance.id)
                   .resource_id(instance.resource_id)
                   .expected_hash(instance.resource_sha256)
                   .actual_hash(std::string_view(row.reference.sha256))
                   .expected_resource_kind(static_cast<std::uint8_t>(asset_resource_kind::prefab))
                   .actual_resource_kind(static_cast<std::uint8_t>(row.kind)));
    const auto* source = assets_.find_prefab(instance.resource_id);
    if (source == nullptr)
        reject(refusal(reason::reference_missing)
                   .resource_id(instance.resource_id)
                   .subject_kind("prefab")
                   .expected_resource_kind(static_cast<std::uint8_t>(asset_resource_kind::prefab)));
    const auto found = bases_.find(source);
    if (found != bases_.end())
        return found->second;
    auto& entry = bases_.try_emplace(source, ordered_prefab(*source)).first->second;
    check_asset(entry.original, assets_);
    check_materializations(entry.original, assets_);
    return entry;
}

void instance_rules::check_base(base_rules& source, const prefab_instance& instance) {
    if (source.checked) {
        placed_sum_.admit(source.original.id, static_cast<std::int64_t>(source.checked->targets.implicit.size()));
    } else {
        auto reconciled = std::make_shared<const reconciled_prefab>(reconcile(ordered_prefab(source.original), {}));
        auto targets = compute_child_set(source.original, assets_, {}, prefab_wire::limits{}.children, &placed_sum_);
        const bool needs_parent = std::ranges::any_of(reconciled->effective.children, parent_required);
        source.checked.emplace(checked_base{std::move(reconciled), std::move(targets), needs_parent});
    }
    const auto& checked = source.checked.value();
    const auto& reconciled = *checked.reconciled;
    require_live_bindings(instance, checked.targets);
    require_parent(instance, checked.needs_parent);
    if (!source.finished) {
        check_asset(reconciled.effective, assets_);
        check_materializations(reconciled.effective, assets_);
        auto retained = live_prefab(reconciled);
        check_retained(retained, source.original, assets_);
        for (const auto& row : reconciled.effective.children)
            if (std::holds_alternative<prefab_marker>(row.value))
                source.markers.push_back(&row);
        source.finished = true;
    }
    if (!source.markers.empty())
        markers_.push_back({&instance, source.markers, {}});
}

void instance_rules::check_modified(base_rules& source, const prefab_instance& instance) {
    const auto& original = source.original;
    check_targets(original, instance);
    if (!source.facts)
        source.facts = std::make_shared<const prefab_definition_facts>(capture_prefab_definition(original));
    const auto reuse = reuse_prefab_children(original, instance.overrides, *source.facts);
    auto reconciled = reconcile(ordered_prefab(original), instance.overrides, &reuse);
    const auto targets =
        compute_child_set(original, assets_, instance.overrides, prefab_wire::limits{}.children, &placed_sum_);
    require_live_bindings(instance, targets);
    auto live = live_prefab(reconciled);
    replay_retained(reconciled, instance.overrides);
    require_parent(instance, std::ranges::any_of(reconciled.effective.children, parent_required));
    check_asset(live, assets_, {}, &reuse);
    check_materializations(live, assets_, &reuse);
    check_retained(reconciled.effective, original, assets_, &reuse);
    check_replacement_assets(instance, assets_.graph());
    marker_batch markers{&instance, {}, {}};
    for (auto& row : live.children)
        if (std::holds_alternative<prefab_marker>(row.value))
            markers.own.push_back(std::move(row));
    if (!markers.own.empty())
        markers_.push_back(std::move(markers));
}

void instance_rules::check(const prefab_instance& instance) {
    auto& source = base(instance);
    if (instance.overrides.empty())
        check_base(source, instance);
    else
        check_modified(source, instance);
}

void instance_rules::retain_bases(prefab_base_cache& cache) const {
    for (const auto& [definition, row] : bases_)
        if (row.checked)
            cache.definitions.try_emplace(definition, row.checked->reconciled);
    for (const auto& [source, entry] : bases_)
        if (entry.facts)
            cache.facts.emplace(source, entry.facts);
}

void instance_rules::check_marker_names(const building_intent_records* intent) const {
    std::vector<marker_label> markers;
    if (intent != nullptr)
        for (const auto& marker : intent->markers)
            markers.push_back({marker.id, marker.name});
    for (const auto& batch : markers_) {
        active_bindings bindings;
        for (const auto& row : batch.instance->bindings.entries)
            if (!row.removed)
                bindings.emplace(child_pair(row.child), row.world_id);
        for (const auto* child : batch.shared)
            markers.push_back(world_marker(*child, *batch.instance, bindings));
        for (const auto& child : batch.own)
            markers.push_back(world_marker(child, *batch.instance, bindings));
    }
    std::vector<refusal> findings;
    marker_collisions(markers, findings, &marker_label::world, true);
    marker_collisions(markers, findings, &marker_label::name, false);
    if (!findings.empty()) {
        auto first = findings.front();
        if (first.reason == reason::out_of_memory)
            reject(first);
        throw collected_refusal({std::move(first), std::move(findings)});
    }
}

} // namespace khaoz::worlddata::map::prefab_document
