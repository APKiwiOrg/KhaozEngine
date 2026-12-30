#include "prefab_remap.hpp"

#include "map_text.hpp"
#include "prefab_reference_edit.hpp"
#include "prefab_slots.hpp"

#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

std::string_view intern(prefab_remap_storage& memory, std::set<std::string_view>& strings, std::string_view text) {
    const auto position = strings.lower_bound(text);
    if (position != strings.end() && *position == text)
        return *position;
    const auto kept = memory.allocate<char>(text.size());
    std::ranges::copy(text, kept.begin());
    return *strings.emplace_hint(position, kept.data(), kept.size());
}

bool owns(const std::set<std::string_view>& strings, std::string_view text) noexcept {
    const auto found = strings.find(text);
    return found != strings.end() && found->data() == text.data();
}

std::string_view resolve_world_binding(prefab_remap_storage& memory, prefab_world_bindings bindings,
                                       prefab_child_key key) {
    const auto world = bindings.find ? bindings.find(bindings.context, key) : std::nullopt;
    if (world && !blank(*world))
        return memory.own(*world);
    auto error = refusal(world ? reason::schema_value_required : reason::reference_missing);
    error.child_key_kind(key.kind).child_key(key.key).child_kind(key.kind).entity_id(key.key).subject_kind(
        "prefab binding");
    if (world)
        error.world_id(*world).field_path("$.bindings.worldId");
    reject(error);
}

prefab_reference world_annotation(prefab_remap_storage& memory, prefab_world_bindings bindings,
                                  prefab_reference reference) {
    const auto id = reference.scope == "World"
                        ? memory.own(reference.id)
                        : resolve_world_binding(memory, bindings, {reference.kind, reference.id});
    return {"World", memory.own(reference.kind), id};
}

class world_edit final : public prefab_reference_edit {
  public:
    world_edit(prefab_remap_storage& storage, std::span<const prefab_reference_slot> slots,
               prefab_world_bindings bindings, std::optional<record_ref> parent_space)
        : prefab_reference_edit(storage), slots_(index_prefab_remap_slots(slots)), bindings_(bindings),
          parent_(parent_space) {}

    std::string_view text(prefab_path path, std::string_view kind, std::string_view id) override {
        if (scope(path, kind, id) == "World")
            return memory.own(id);
        if (id != prefab_parent_id)
            return resolve_world_binding(memory, bindings_, {kind, id});
        if (!parent_)
            reject(missing_parent(path, kind, id));
        return memory.own(parent_->id);
    }

    std::optional<record_ref> replace_record(prefab_path path, std::string_view name, record_ref value) override {
        if (value.id != prefab_parent_id || scope(path.field(name, "/id"), "Record", value.id) != "Local")
            return {};
        if (!parent_) {
            auto error = missing_parent(path.field(name), "Record", value.id);
            error.record_id(value.id).patch(value.anchor);
            reject(error);
        }
        auto result = *parent_;
        result.id = memory.own(result.id);
        result.anchor.surface_id = memory.own(result.anchor.surface_id);
        return result;
    }

  private:
    std::string_view scope(prefab_path path, std::string_view kind, std::string_view id) const {
        const auto rendered = path.text();
        const auto found = slots_.find(rendered.view());
        if (found == slots_.end())
            reject(refusal(reason::reference_missing).reference_path(rendered.view()).child_kind(kind).entity_id(id));
        return found->second->target.scope;
    }

    static refusal missing_parent(prefab_path path, std::string_view kind, std::string_view id) noexcept {
        const auto rendered = path.text();
        refusal result(reason::authored_value_required);
        result.field_path("$.parentSpace").reference_path(rendered.view()).child_kind(kind).entity_id(id);
        return result;
    }

    prefab_slot_table slots_;
    prefab_world_bindings bindings_;
    std::optional<record_ref> parent_;
};

prefab_child remap_child(prefab_remap_storage& memory, const prefab_child& child, prefab_world_bindings bindings,
                         std::optional<record_ref> parent_space, remapped_slots slots = remapped_slots::listed) {
    world_edit edit(memory, child.references, bindings, parent_space);
    auto value = rewrite_prefab_value(child.value, edit);
    const auto id = resolve_world_binding(memory, bindings, child.key);
    set_remapped_definition(value, id, memory);
    const auto annotation = [&](prefab_reference value_ref) { return world_annotation(memory, bindings, value_ref); };
    if (auto* light = std::get_if<prefab_light>(&value); light && light->owner)
        light->owner = annotation(*light->owner);
    if (auto* roof = std::get_if<prefab_roof_link>(&value)) {
        roof->roof = annotation(roof->roof);
        for (auto& room : roof->rooms)
            room = annotation(room);
        for (auto& group : roof->groups)
            group = annotation(group);
    }
    if (auto* group = std::get_if<prefab_roof_group>(&value))
        for (auto& room : group->rooms)
            room = annotation(room);
    prefab_child published{{memory.own(child.key.kind), memory.own(child.key.key)},
                           std::move(value),
                           child.local_transform,
                           {},
                           memory.own(child.payload_kind)};
    if (slots == remapped_slots::listed)
        published.references = remapped_prefab_slots(published, memory, true);
    return published;
}

} // namespace

prefab_child remap_effective_child(prefab_remap_storage& memory, const prefab_child& child,
                                   prefab_world_bindings bindings, std::optional<record_ref> parent,
                                   remapped_slots slots) {
    return remap_child(memory, child, bindings, parent, slots);
}

std::string_view prefab_remap_storage::own(std::string_view text) { return intern(*this, strings, text); }

std::string_view prefab_remap_storage::scoped(std::string_view text, bool local) {
    return intern(*this, local ? local_strings : world_strings, text);
}

std::optional<std::string_view> prefab_remap_storage::scope(std::string_view text) const noexcept {
    if (owns(local_strings, text))
        return "Local";
    if (owns(world_strings, text))
        return "World";
    return {};
}

void prefab_remap_storage::seal() noexcept {
    strings.clear();
    local_strings.clear();
    world_strings.clear();
}

water_domain prefab_remap_storage::copy(water_domain source) {
    if (borrow_geometry)
        return source;
    auto rings = allocate<water_ring>(source.rings.size());
    std::ranges::transform(source.rings, rings.begin(), [&](water_ring ring) { return copy(ring); });
    return {source.frame, copy(source.rects), rings};
}

prefab_child_product::prefab_child_product() : storage_(std::make_unique<prefab_remap_storage>()) {}
prefab_child_product::~prefab_child_product() = default;

prefab_slot_table index_prefab_remap_slots(std::span<const prefab_reference_slot> slots) {
    prefab_slot_table result;
    for (const auto& slot : slots)
        if (!result.try_emplace(slot.path, &slot).second)
            reject(refusal(reason::identity_duplicate).reference_path(slot.path));
    return result;
}

std::vector<prefab_reference_slot> remapped_prefab_slots(const prefab_child& child, prefab_remap_storage& memory,
                                                         bool world) {
    struct output {
        prefab_remap_storage& memory;
        bool world;
        std::vector<prefab_reference_slot> slots;
    } state{memory, world, {}};
    auto error = walk_prefab_child(
        child,
        {&state, [](void* context, const prefab_occurrence& occurrence) noexcept -> std::optional<refusal> {
             auto& current = *static_cast<output*>(context);
             const auto path = occurrence.path.text();
             const auto scope =
                 current.world ? std::optional<std::string_view>("World") : current.memory.scope(occurrence.id);
             if (!scope) {
                 refusal detail(reason::prefab_reference_scope_missing);
                 detail.reference_path(path.view()).child_kind(occurrence.kind).entity_id(occurrence.id);
                 if (occurrence.patch)
                     detail.patch(*occurrence.patch);
                 if (occurrence.record)
                     detail.record_id(occurrence.record->id);
                 return detail;
             }
             try {
                 current.slots.push_back({current.memory.own(path.view()), {*scope, occurrence.kind, occurrence.id}});
                 return {};
             } catch (const std::bad_alloc&) {
                 return refusal(reason::out_of_memory);
             } catch (const std::length_error&) {
                 return refusal(reason::out_of_memory);
             }
         }});
    if (error)
        reject(*error);
    std::ranges::sort(state.slots, [](const auto& left, const auto& right) { return left.path < right.path; });
    // Without the room that growing left, because a scene keeps the list.
    return {state.slots.begin(), state.slots.end()};
}

prefab_remap_result remap_prefab_child(const prefab_child& child, prefab_world_bindings bindings,
                                       std::optional<record_ref> parent_space) noexcept {
    try {
        prefab_remap_draft output;
        output.children().push_back(remap_child(output.storage(), child, bindings, parent_space));
        return std::unique_ptr<const prefab_child_product>(std::move(output.product));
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

prefab_asset_product::prefab_asset_product() : storage_(std::make_unique<prefab_remap_storage>()) {}
prefab_asset_product::~prefab_asset_product() = default;

prefab_asset_remap_result remap_prefab_asset(const prefab_asset& asset, prefab_world_bindings bindings,
                                             std::optional<record_ref> parent_space) noexcept {
    try {
        auto output = std::unique_ptr<prefab_asset_product>(new prefab_asset_product);
        auto& memory = *output->storage_;
        auto& mapped = output->asset_;
        const auto annotation = [&](prefab_reference value_ref) {
            return world_annotation(memory, bindings, value_ref);
        };
        mapped.payload_version = asset.payload_version;
        mapped.id = memory.own(asset.id);
        mapped.versioned_id = asset.versioned_id;
        mapped.children.reserve(asset.children.size());
        for (const auto& child : asset.children)
            mapped.children.push_back(remap_child(memory, child, bindings, parent_space));
        mapped.roofs.reserve(asset.roofs.size());
        std::ranges::transform(asset.roofs, std::back_inserter(mapped.roofs), annotation);
        mapped.materialized_attachments.reserve(asset.materialized_attachments.size());
        for (const auto& attachment : asset.materialized_attachments) {
            auto retained = attachment;
            retained.placement = annotation(attachment.placement);
            retained.resource_id = memory.own(attachment.resource_id);
            retained.resource_sha256 = memory.own(attachment.resource_sha256);
            retained.kind = memory.own(attachment.kind);
            for (auto& child : retained.children) {
                child.child = annotation(child.child);
                child.source_digest = memory.own(child.source_digest);
            }
            mapped.materialized_attachments.push_back(std::move(retained));
        }
        return std::unique_ptr<const prefab_asset_product>(std::move(output));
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

} // namespace khaoz::worlddata::map
