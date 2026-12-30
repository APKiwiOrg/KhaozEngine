#include "prefab_identity.hpp"

#include "building_intent.hpp"
#include "map_root.hpp"
#include "map_text.hpp"
#include "map_write.hpp"
#include "prefab_binding_order.hpp"
#include "prefab_set.hpp"
#include "refusal_error.hpp"
#include "resource_transforms.hpp"
#include "water_block.hpp"

#include <cstdint>
#include <map>
#include <new>
#include <set>
#include <stdexcept>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using identity_key = std::pair<std::string_view, std::string_view>;

struct reservation {
    const prefab_instance* instance;
    const prefab_binding* binding;
};

struct transfer_owner {
    const prefab_binding_transfer* transfer;
    std::int64_t count = 0;
};

refusal failed(refusal_reason reason, identity_key key, std::string_view subject,
               std::optional<std::string_view> instance = {}, const prefab_child_key* child = nullptr) noexcept {
    refusal result(reason);
    result.child_kind(key.first).entity_id(key.second).world_id(key.second).subject_kind(subject);
    if (instance)
        result.instance_id(*instance);
    if (child)
        result.child_key(child->key).child_key_kind(child->kind);
    return result;
}

bool matches(const reservation& reserved, const prefab_binding_transfer& transfer) noexcept {
    return reserved.instance->removed && reserved.instance->unpacked && reserved.instance->id == transfer.instance_id &&
           !reserved.binding->removed &&
           prefab_binding_fields(*reserved.binding) == prefab_binding_fields(transfer.binding);
}

class identity_registry {
  public:
    explicit identity_registry(const prefab_set_records& set) : set_(set) {
        const auto instances = stable_row_order(
            std::span(set.instances), [](const auto& a, const auto& b) { return ordinal_compare(a.id, b.id); });
        for (const auto* instance : instances) {
            for (const auto& binding : instance->bindings.entries) {
                const identity_key key{binding.child.kind, binding.world_id};
                if (!bound_.try_emplace(key, reservation{instance, &binding}).second)
                    reject(failed(refusal_reason::identity_duplicate, key, "prefab binding", instance->id,
                                  &binding.child));
            }
        }
        for (const auto& transfer : set.transfers) {
            const identity_key key{transfer.binding.child.kind, transfer.binding.world_id};
            const auto reserved = bound_.find(key);
            if (reserved != bound_.end() && !matches(reserved->second, transfer))
                reject(failed(refusal_reason::authored_ownership_mismatch, key, "prefab transfer", transfer.instance_id,
                              &transfer.binding.child));
            if (!transfers_.try_emplace(key, transfer_owner{&transfer}).second)
                reject(failed(refusal_reason::identity_duplicate, key, "prefab transfer", transfer.instance_id,
                              &transfer.binding.child));
        }
        for (const auto& row : set.attachments)
            if (!row.retired)
                attached_.try_emplace(row.placement_id, false);
    }

    void globals(const map_root& root) {
        if (const auto* water = root.water()) {
            for (const auto& medium : water->media())
                add({"WaterMedium", medium.key});
            for (const auto& body : water->bodies())
                add({"WaterBody", body.id});
        }
        if (const auto* building = root.building_intent()) {
            const auto& intent = building->data();
            for (const auto& light : intent.lights)
                add({"Light", light.id});
            for (const auto& marker : intent.markers)
                add({"Marker", marker.id});
            for (const auto& roof : intent.roof_links)
                add({"RoofLink", roof.id});
            for (const auto& group : intent.roof_groups)
                add({"RoofGroup", group.id});
            for (const auto& storey : intent.storeys)
                if (!storey.instance_id)
                    add({"Storey", storey.id});
        }
    }

    void surfaces(const map_root& root) {
        for (const auto& surface : root.surfaces())
            add({"Surface", surface.id ? std::string_view(*surface.id) : std::string_view{}});
    }

    void record(prefab_identity_record row) {
        add({"Record", row.id});
        if (!set_.attachments.empty())
            anchors_.insert_or_assign(row.id, row.anchor);
    }

    void placement(const prefab_identity_placement& row) {
        const identity_key key{"Placement", row.id};
        const auto* transfer = add(key);
        if (const auto wanted = attached_.find(row.id); wanted != attached_.end())
            wanted->second = true;
        if (transfer && row.numeric_id != transfer->binding.numeric_id) {
            auto error = failed(refusal_reason::authored_ownership_mismatch, key, "standalone owner",
                                transfer->instance_id, &transfer->binding.child);
            error.placement_id(row.id);
            if (row.numeric_id)
                error.numeric_id(*row.numeric_id);
            if (transfer->binding.numeric_id)
                error.expected_numeric_id(*transfer->binding.numeric_id);
            reject(error);
        }
    }

    void finish(const map_root& root) const {
        const auto ordered = stable_row_order(std::span(set_.transfers), [](const auto& a, const auto& b) {
            return ordinal_compare(a.binding.world_id, b.binding.world_id);
        });
        for (const auto* transfer : ordered) {
            const identity_key key{transfer->binding.child.kind, transfer->binding.world_id};
            const auto owner = transfers_.find(key);
            if (!transfer->retired && owner->second.count != 1)
                reject(failed(refusal_reason::authored_ownership_mismatch, key, "standalone owner",
                              transfer->instance_id, &transfer->binding.child)
                           .actual_count(owner->second.count)
                           .expected_count(1));
        }
        if (!set_.attachments.empty())
            attachments(root);
    }

  private:
    const prefab_binding_transfer* add(identity_key key) {
        const auto owner = transfers_.find(key);
        if (owner == transfers_.end()) {
            const auto reserved = bound_.find(key);
            if (reserved != bound_.end())
                reject(failed(refusal_reason::identity_duplicate, key, "standalone owner",
                              reserved->second.instance->id, &reserved->second.binding->child));
            return nullptr;
        }
        const auto* transfer = owner->second.transfer;
        if (transfer->retired)
            reject(failed(refusal_reason::identity_reserved, key, "standalone owner", transfer->instance_id,
                          &transfer->binding.child));
        ++owner->second.count;
        return transfer;
    }

    void attachment_anchor(identity_key key, const prefab_attachment_transfer& row,
                           const prefab_attachment_child& child, std::string_view instance) const {
        const auto actual = anchors_.find(child.world_id);
        if (child.anchor && actual != anchors_.end() && actual->second == *child.anchor)
            return;
        const auto reason = !child.anchor              ? refusal_reason::schema_value_required
                            : actual == anchors_.end() ? refusal_reason::reference_missing
                                                       : refusal_reason::authored_ownership_mismatch;
        auto error = failed(reason, key, "attachment anchor", instance, &child.local_child);
        error.placement_id(row.placement_id).field_path("$.anchor");
        if (child.anchor)
            error.patch(*child.anchor);
        if (actual != anchors_.end())
            error.actual_anchor(actual->second);
        reject(error);
    }

    const prefab_binding_transfer& attachment_transfer(identity_key key, const prefab_attachment_transfer& row,
                                                       const prefab_attachment_child& child) const {
        const auto at = transfers_.find(key);
        if (at == transfers_.end())
            reject(failed(refusal_reason::reference_missing, key, "attachment transfer", {}, &child.local_child)
                       .placement_id(row.placement_id));
        const auto& transfer = *at->second.transfer;
        if (transfer.retired != row.retired || transfer.binding.child.kind != child.local_child.kind ||
            transfer.binding.child.key != child.local_child.key)
            reject(failed(refusal_reason::authored_ownership_mismatch, key, "attachment transfer", transfer.instance_id,
                          &child.local_child)
                       .placement_id(row.placement_id));
        return transfer;
    }

    void attachments(const map_root& root) const {
        std::map<identity_key, std::string_view> pins;
        if (const auto* poses = root.resource_transforms())
            for (const auto& pose : poses->rows())
                pins.try_emplace(identity_key{pose.kind, pose.owner_id}, pose.source_digest);
        std::set<identity_key> producers;
        for (const auto& row : set_.attachments) {
            if (!row.retired && !attached_.find(row.placement_id)->second)
                reject(failed(refusal_reason::authored_ownership_mismatch, {"Placement", row.placement_id},
                              "attachment owner")
                           .placement_id(row.placement_id));
            for (const auto& child : row.children) {
                const identity_key key{child.local_child.kind, child.world_id};
                if (!producers.insert(key).second)
                    reject(
                        failed(refusal_reason::identity_duplicate, key, "attachment producer", {}, &child.local_child)
                            .placement_id(row.placement_id));
                const auto& transfer = attachment_transfer(key, row, child);
                if (row.retired)
                    continue;
                if (child.local_child.kind == "Record")
                    attachment_anchor(key, row, child, transfer.instance_id);
                const auto pin = pins.find(key);
                if (pin == pins.end())
                    reject(failed(refusal_reason::schema_value_required, key, "standalone descriptor pin",
                                  transfer.instance_id, &child.local_child)
                               .placement_id(row.placement_id)
                               .field_path("$.nativeResourceTransforms"));
                if (pin->second != child.source_digest)
                    reject(failed(refusal_reason::digest_mismatch, key, "standalone descriptor pin",
                                  transfer.instance_id, &child.local_child)
                               .placement_id(row.placement_id)
                               .expected_hash(pin->second)
                               .actual_hash(child.source_digest));
            }
        }
    }

    const prefab_set_records& set_;
    std::map<identity_key, reservation> bound_;
    std::map<identity_key, transfer_owner> transfers_;
    std::map<std::string_view, patch_key_view> anchors_;
    // Keyed by the attachment's own text, because the text of a tile's placement ends with its tile.
    std::map<std::string_view, bool> attached_;
};

template <typename Work> std::optional<refusal> guard_identity(Work work) noexcept {
    try {
        return work();
    } catch (refusal_error& error) {
        return std::move(error.detail);
    } catch (const std::bad_alloc&) {
        return refusal(refusal_reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(refusal_reason::out_of_memory);
    }
}

} // namespace

struct prefab_identity_registry::state {
    explicit state(const prefab_set_records& set) : registry(set) {}
    identity_registry registry;
};

prefab_identity_registry::prefab_identity_registry(const map_root& root) : root_(root) {
    if (const auto* block = root.prefabs()) {
        state_ = std::make_unique<state>(block->data());
        state_->registry.globals(root);
        state_->registry.surfaces(root);
    }
}

prefab_identity_registry::~prefab_identity_registry() = default;

prefab_identity_registry_result prefab_identity_registry::start(const map_root& root) noexcept {
    try {
        return std::unique_ptr<prefab_identity_registry>(new prefab_identity_registry(root));
    } catch (const std::bad_alloc&) {
        return refusal(refusal_reason::out_of_memory);
    } catch (refusal_error& error) {
        return std::move(error.detail);
    } catch (const std::length_error&) {
        return refusal(refusal_reason::out_of_memory);
    }
}

std::optional<refusal> prefab_identity_registry::add_record(prefab_identity_record record) noexcept {
    return guard_identity([&]() -> std::optional<refusal> {
        if (state_)
            state_->registry.record(record);
        return {};
    });
}

std::optional<refusal> prefab_identity_registry::add_placement(const prefab_identity_placement& placement) noexcept {
    return guard_identity([&]() -> std::optional<refusal> {
        if (state_)
            state_->registry.placement(placement);
        return {};
    });
}

std::optional<refusal> prefab_identity_registry::finish() const noexcept {
    return guard_identity([&]() -> std::optional<refusal> {
        if (state_)
            state_->registry.finish(root_);
        return {};
    });
}

std::optional<refusal> validate_prefab_identity(const map_root& root,
                                                std::span<const prefab_identity_placement> placements,
                                                std::span<const prefab_identity_record> indexed_records) noexcept {
    if (!root.prefabs())
        return {};
    return guard_identity([&]() -> std::optional<refusal> {
        auto started = prefab_identity_registry::start(root);
        if (const auto* error = std::get_if<refusal>(&started))
            return *error;
        auto* available = std::get_if<std::unique_ptr<prefab_identity_registry>>(&started);
        if (!available)
            return refusal(refusal_reason::prefab_state_unreadable);
        auto& registry = **available;
        const auto patches = stable_row_order(root.patches(), [](const surface_patch& a, const surface_patch& b) {
            return key_compare(a.data().key, b.data().key);
        });
        for (const auto* patch : patches)
            for (const auto& record : patch->data().records)
                if (auto error = registry.add_record({record.id, patch->data().key}))
                    return error;
        for (const auto& record : indexed_records)
            if (auto error = registry.add_record(record))
                return error;
        for (const auto& placement : placements)
            if (auto error = registry.add_placement(placement))
                return error;
        return registry.finish();
    });
}

} // namespace khaoz::worlddata::map
