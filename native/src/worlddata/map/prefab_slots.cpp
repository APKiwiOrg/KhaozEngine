#include "prefab_slots.hpp"

#include "map_json.hpp"

#include <map>
#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;
using role = prefab_occurrence_role;

bool same_pose(const prefab_transform& first, const prefab_transform& second) noexcept {
    return first.position.x == second.position.x && first.position.y == second.position.y &&
           first.position.z == second.position.z && first.yaw_radians == second.yaw_radians &&
           first.scale == second.scale;
}

struct slot_check {
    const prefab_slot_targets& targets;
    std::optional<prefab_transform> record_pose;
    std::optional<prefab_child_key> child;
    std::optional<std::string_view> resource_id;
    std::map<std::string_view, const prefab_reference_slot*, std::less<>> by_path{};

    refusal failure(reason code, const prefab_occurrence* occurrence = nullptr,
                    const prefab_reference_slot* slot = nullptr) const noexcept {
        refusal result(code);
        result.field_path("$.references");
        if (child)
            result.child_key(child->key).child_key_kind(child->kind);
        if (resource_id)
            result.resource_id(*resource_id);
        if (occurrence) {
            const auto path = occurrence->path.text();
            result.reference_path(path.view()).expected_child_kind(occurrence->kind);
            if (occurrence->record)
                result.record_id(occurrence->record->id);
            if (occurrence->patch)
                result.patch(*occurrence->patch);
        } else if (slot && slot->path.data()) {
            result.reference_path(slot->path);
        }
        if (slot && slot->target.kind.data()) {
            const auto& target = slot->target;
            result.child_kind(target.kind);
            if (target.id.data())
                result.entity_id(target.id);
            else if (occurrence)
                result.entity_id(occurrence->id);
            std::int32_t scope = 0;
            if (target.scope == "Local" || target.scope == "World")
                result.reference_scope(target.scope == "World" ? 1 : 0);
            else if (parse_integer(target.scope, scope)) {
                if (scope >= 0 && scope <= 255)
                    result.reference_scope(static_cast<std::uint8_t>(scope));
                if (code == reason::schema_enum_unsupported)
                    result.actual_integer(scope);
            }
        } else if (occurrence) {
            result.entity_id(occurrence->id).child_kind(occurrence->kind);
        }
        if (code == reason::schema_enum_unsupported)
            result.enum_type("MapPrefabReferenceScope");
        return result;
    }

    std::optional<refusal> index(std::span<const prefab_reference_slot> slots) {
        for (const auto& slot : slots) {
            if (!slot.path.data() || !slot.target.kind.data())
                return failure(reason::schema_value_required, nullptr, &slot);
            if (!by_path.try_emplace(slot.path, &slot).second)
                return failure(reason::identity_duplicate, nullptr, &slot);
        }
        return {};
    }

    bool same_anchor_scope(prefab_path id_path, std::string_view scope) const noexcept {
        const auto path = id_path.with_member("/anchor/surfaceId").text();
        const auto found = by_path.find(path.view());
        return found != by_path.end() && found->second->target.scope == scope;
    }

    static std::optional<reason> parent_error(const prefab_occurrence& occurrence, bool local) noexcept {
        if (!local)
            return reason::authored_value_mismatch;
        const bool record = occurrence.role == role::record_id || occurrence.role == role::record_anchor;
        if (!occurrence.space || (!record && occurrence.role != role::space_text))
            return reason::authored_reference_kind_invalid;
        if (record && (!occurrence.record || occurrence.record->id != prefab_parent_id ||
                       occurrence.record->anchor != patch_key_view{prefab_parent_id, 0, 0}))
            return reason::authored_ownership_mismatch;
        return {};
    }

    std::optional<refusal> validate(const prefab_occurrence& occurrence) const noexcept {
        const auto path = occurrence.path.text();
        const auto found = by_path.find(path.view());
        if (found == by_path.end())
            return failure(reason::reference_missing, &occurrence);
        const auto& slot = *found->second;
        const auto& target = slot.target;
        if (target.kind != occurrence.kind)
            return failure(reason::authored_reference_kind_invalid, &occurrence, &slot);
        if (!target.id.data() || target.id != occurrence.id)
            return failure(reason::authored_value_mismatch, &occurrence, &slot);
        const bool local = target.scope == "Local";
        if (!local && target.scope != "World")
            return failure(reason::schema_enum_unsupported, &occurrence, &slot);
        if (occurrence.role == role::patch_key && !local && path.view().starts_with("/patches/") &&
            path.view().ends_with("/key/surfaceId"))
            return failure(reason::authored_ownership_mismatch, &occurrence, &slot);
        if (occurrence.role == role::record_id && !same_anchor_scope(occurrence.path, target.scope))
            return failure(reason::authored_ownership_mismatch, &occurrence, &slot);
        if (occurrence.id == prefab_parent_id || (occurrence.role == role::record_anchor && occurrence.record &&
                                                  occurrence.record->id == prefab_parent_id)) {
            if (const auto code = parent_error(occurrence, local))
                return failure(*code, &occurrence, &slot);
            return {};
        }
        if (!local)
            return {};
        const prefab_child_key key{target.kind, target.id};
        if (!targets.has || !targets.has(targets.context, key))
            return failure(reason::reference_missing, &occurrence, &slot);
        if (occurrence.role == role::record_id && (!targets.deferred || !targets.deferred(targets.context, key))) {
            prefab_slot_anchor anchor{};
            if (occurrence.record) {
                if (targets.compare_anchor) {
                    anchor = targets.compare_anchor(targets.context, target.id, occurrence.record->anchor);
                } else if (targets.anchor) {
                    const auto actual = targets.anchor(targets.context, target.id);
                    if (actual)
                        anchor = {*actual == occurrence.record->anchor, refusal_key(*actual)};
                }
            }
            if (!anchor.matches) {
                auto result = failure(reason::authored_ownership_mismatch, &occurrence, &slot);
                if (anchor.actual)
                    result.actual_anchor(*anchor.actual);
                return result;
            }
        }
        if ((occurrence.role == role::patch_key || occurrence.role == role::record_anchor) &&
            (!occurrence.patch || !targets.has_patch || !targets.has_patch(targets.context, *occurrence.patch)))
            return failure(reason::reference_missing, &occurrence, &slot);
        if (record_pose && (target.kind == "Record" || target.kind == "Surface")) {
            const auto pose = targets.pose ? targets.pose(targets.context, key) : std::nullopt;
            if (!pose || !same_pose(*pose, *record_pose))
                return failure(reason::authored_ownership_mismatch, &occurrence, &slot);
        }
        return {};
    }
};

template <typename Walk>
std::optional<refusal> validate_slots(const prefab_slot_targets& targets, std::optional<prefab_transform> record_pose,
                                      std::optional<prefab_child_key> child,
                                      std::optional<std::string_view> resource_id,
                                      std::span<const prefab_reference_slot> slots, Walk walk) noexcept {
    try {
        slot_check check{targets, record_pose, child, resource_id};
        if (auto error = check.index(slots))
            return error;
        std::int64_t count = 0;
        if (auto error = walk(prefab_occurrence_visitor{
                &count, [](void* context, const prefab_occurrence&) noexcept -> std::optional<refusal> {
                    ++*static_cast<std::int64_t*>(context);
                    return {};
                }}))
            return error;
        if (static_cast<std::uint64_t>(count) != slots.size()) {
            auto error = check.failure(reason::schema_array_length_mismatch);
            error.actual_count(static_cast<std::int64_t>(slots.size())).expected_count(count);
            return error;
        }
        return walk(prefab_occurrence_visitor{&check, [](void* context, const prefab_occurrence& occurrence) noexcept {
                                                  return static_cast<const slot_check*>(context)->validate(occurrence);
                                              }});
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(reason::out_of_memory);
    }
}

} // namespace

std::optional<refusal> validate_prefab_slots(const prefab_child& child, const prefab_slot_targets& targets,
                                             std::optional<prefab_transform> record_pose,
                                             std::optional<std::string_view> resource_id) noexcept {
    return validate_slots(targets, record_pose, child.key, resource_id, child.references,
                          [&](prefab_occurrence_visitor visitor) { return walk_prefab_child(child, visitor); });
}

std::optional<refusal>
validate_support_slots(std::span<const prefab_reference_slot> slots, const prefab_slot_targets& targets,
                       std::span<const prefab_surface> surfaces, std::span<const surface_patch> patches,
                       const std::optional<record_ref>& space, std::string_view resource_id) noexcept {
    return validate_slots(targets, {}, {}, resource_id, slots, [&](prefab_occurrence_visitor visitor) {
        return walk_prefab_support(surfaces, patches, space, visitor);
    });
}

} // namespace khaoz::worlddata::map
