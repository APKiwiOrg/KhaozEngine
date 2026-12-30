#include "prefab_bindings.hpp"

#include "prefab_binding_order.hpp"
#include "prefab_document_values.hpp"

namespace khaoz::worlddata::map::prefab_document {
namespace {

void check_binding(const prefab_binding& value) {
    require_key(value.child);
    require_text(value.world_id);
    if (value.numeric_id && (*value.numeric_id <= 0 || value.child.kind != "Placement")) {
        const bool below = *value.numeric_id <= 0;
        auto error = refusal(below ? reason::value_outside_range : reason::authored_reference_kind_invalid)
                         .child_kind(value.child.kind)
                         .world_id(value.world_id)
                         .numeric_id(*value.numeric_id)
                         .field_path(below ? "$.numericId" : "$.child.kind")
                         .subject_kind("prefab binding");
        child_subject(error, value.child);
        if (below)
            error.minimum_integer(1);
        else
            error.expected_child_kind("Placement");
        reject(error);
    }
}

refusal binding_mismatch(const prefab_instance& instance, const prefab_binding& value, std::string_view subject) {
    auto error = refusal(reason::authored_ownership_mismatch)
                     .instance_id(instance.id)
                     .world_id(value.world_id)
                     .subject_kind(subject);
    child_subject(error, value.child);
    return error;
}

void check_attached_child(const prefab_attachment_transfer& row, const prefab_attachment_child& child) {
    require_key(child.local_child);
    require_text(child.world_id);
    require_pose(child.owner_local_pose, "$.ownerLocalPose");
    require_digest(child.source_digest);
    if (child.anchor)
        require_text(child.anchor->surface_id);
    const auto kind = child.local_child.kind;
    const auto attachment = attachment_kind(row.kind);
    if (attachment == 0 ? kind != "Surface" && kind != "Record" : kind != "Light") {
        auto error = refusal(reason::authored_reference_kind_invalid)
                         .attachment_kind(attachment)
                         .child_kind(kind)
                         .placement_id(row.placement_id)
                         .resource_id(row.resource_id)
                         .world_id(child.world_id);
        reject(child_subject(error, child.local_child));
    }
}

} // namespace

transfer_index::transfer_index(std::span<const prefab_binding_transfer> transfers) {
    std::int32_t ordinal = 0;
    for (const auto& transfer : transfers) {
        auto& group = transfers_[transfer.instance_id];
        if (!group.by_child.emplace(child_pair(transfer.binding.child), &transfer).second) {
            auto error = refusal(reason::identity_duplicate)
                             .instance_id(transfer.instance_id)
                             .subject_kind("transfer")
                             .index(ordinal);
            reject(child_entity(error, transfer.binding.child));
        }
        group.ordered.push_back(&transfer);
        ++ordinal;
    }
}

void transfer_index::check_removed(const prefab_instance& instance) const {
    const auto found = transfers_.find(instance.id);
    if (!instance.unpacked) {
        if (found != transfers_.end())
            reject(refusal(reason::authored_ownership_mismatch)
                       .instance_id(instance.id)
                       .field_path("$.unpacked")
                       .subject_kind("transfer source"));
        return;
    }

    std::set<std::pair<std::string_view, std::string_view>> inventory;
    for (const auto& value : instance.bindings.entries) {
        const auto key = child_pair(value.child);
        inventory.insert(key);
        const prefab_binding_transfer* transfer = nullptr;
        if (found != transfers_.end()) {
            const auto row = found->second.by_child.find(key);
            if (row != found->second.by_child.end())
                transfer = row->second;
        }
        if (value.removed) {
            if (transfer != nullptr)
                reject(binding_mismatch(instance, value, "dormant source binding").actual_count(1).expected_count(0));
        } else if (transfer == nullptr || prefab_binding_fields(transfer->binding) != prefab_binding_fields(value)) {
            reject(binding_mismatch(instance, value, "transferred source binding")
                       .actual_count(transfer == nullptr ? 0 : 1)
                       .expected_count(1));
        }
    }
    if (found != transfers_.end())
        for (const auto* row : found->second.ordered)
            if (!inventory.contains(child_pair(row->binding.child)))
                reject(binding_mismatch(instance, row->binding, "retained source inventory"));
}

void check_bindings(const prefab_bindings& bindings) {
    unique(
        bindings.entries, "binding", [](const auto& row) { return child_pair(row.child); },
        [](refusal& error, const auto& row) { child_entity(error, row.child); });
    for (const auto& value : bindings.entries)
        check_binding(value);
}

void check_transfer(const prefab_binding_transfer& transfer) {
    require_text(transfer.instance_id);
    check_binding(transfer.binding);
}

void check_attachments(std::span<const prefab_attachment_transfer> attachments) {
    unique(
        attachments, "attachment transfer",
        [](const auto& row) { return std::tuple(row.placement_id, row.kind, row.resource_id); },
        [](refusal& error, const auto& row) {
            error.placement_id(row.placement_id)
                .attachment_kind(attachment_kind(row.kind))
                .resource_id(row.resource_id);
        });
    for (const auto& row : attachments) {
        require_text(row.placement_id);
        require_text(row.resource_id);
        require_digest(row.resource_sha256);
        static_cast<void>(attachment_kind(row.kind));
        unique(
            row.children, "attached child", [](const auto& child) { return child_pair(child.local_child); },
            [](refusal& error, const auto& child) { child_entity(error, child.local_child); });
        for (const auto& child : row.children)
            check_attached_child(row, child);
    }
}

} // namespace khaoz::worlddata::map::prefab_document
