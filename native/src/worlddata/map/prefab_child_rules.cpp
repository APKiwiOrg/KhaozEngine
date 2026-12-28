#include "prefab_child_rules.hpp"

#include "annotation_rules.hpp"
#include "common/fp_scope.hpp"
#include "prefab_child_codec.hpp"
#include "prefab_rule_values.hpp"
#include "water_block.hpp"

#include <set>

namespace khaoz::worlddata::map {
namespace {

using namespace prefab_rules;

void with_child(refusal& error, const prefab_child_key& key) noexcept {
    error.child_key(key.key).child_key_kind(key.kind);
}

[[nodiscard]] std::optional<refusal> check_key(const prefab_child_key& key) noexcept {
    if (!prefab_wire::is_prefab_child_kind(key.kind)) {
        refusal error(reason::schema_enum_unsupported);
        error.field_path("$.key.kind").child_kind(key.kind);
        error.enum_type("MapPrefabChildKind");
        with_enum_number(error, key.kind);
        with_text(error, key.key);
        return error;
    }
    if (blank(key.key)) {
        auto error = required_text(key.key);
        error.field_path("$.key.key").child_kind(key.kind);
        return error;
    }
    return std::nullopt;
}

[[nodiscard]] std::optional<refusal> check_pose(prefab_transform pose, const prefab_child_key* key = nullptr) noexcept {
    if (auto error = vector_error(pose.position, key ? "$.localTransform.position" : ""))
        return error;
    const bool bad_yaw = !std::isfinite(pose.yaw_radians);
    if (bad_yaw || !std::isfinite(pose.scale) || pose.scale <= 0) {
        auto error = numeric_error(bad_yaw ? pose.yaw_radians : pose.scale);
        if (key) {
            with_child(error, *key);
            error.field_path(bad_yaw ? "$.localTransform.yawRadians" : "$.localTransform.scale");
        }
        return error;
    }
    return std::nullopt;
}

[[nodiscard]] refusal missing_member(const prefab_child_key& key, std::string_view path) noexcept {
    auto error = required_text(key.key);
    error.field_path(path).child_kind(key.kind);
    with_child(error, key);
    error.subject_kind("prefab child");
    return error;
}

[[nodiscard]] std::optional<refusal> check_required_members(const prefab_child& child) noexcept {
    const auto* medium = std::get_if<prefab_medium_child>(&child.value);
    const auto* body = std::get_if<prefab_water_child>(&child.value);
    if ((medium && !medium->water) || (body && !body->water))
        return missing_member(child.key, "$.value");
    return std::nullopt;
}

struct payload_identity {
    const prefab_child_key& key;

    prefab_child_key operator()(const prefab_placement& value) const noexcept { return {"Placement", value.id}; }
    prefab_child_key operator()(const prefab_surface_child& value) const noexcept {
        return {"Surface", value.surface.id};
    }
    prefab_child_key operator()(const prefab_record_child& value) const noexcept {
        return {"Record", value.envelope.data().records.front().id};
    }
    prefab_child_key operator()(std::string_view) const noexcept { return {"Storey", key.key}; }
    prefab_child_key operator()(const prefab_medium_child& value) const noexcept {
        return {"WaterMedium", static_cast<const water_block&>(*value.water).media().front().key};
    }
    prefab_child_key operator()(const prefab_water_child& value) const noexcept {
        return {"WaterBody", static_cast<const water_block&>(*value.water).bodies().front().id};
    }
    prefab_child_key operator()(const prefab_light& value) const noexcept { return {"Light", value.id}; }
    prefab_child_key operator()(const prefab_marker& value) const noexcept { return {"Marker", value.id}; }
    prefab_child_key operator()(const prefab_roof_link& value) const noexcept { return {"RoofLink", value.id}; }
    prefab_child_key operator()(const prefab_roof_group& value) const noexcept { return {"RoofGroup", value.id}; }
};

[[nodiscard]] std::optional<refusal> check_placement(const prefab_placement& value,
                                                     const prefab_child& child) noexcept {
    const auto& pose = child.local_transform;
    if (value.numeric_id) {
        refusal error(reason::authored_ownership_mismatch);
        with_child(error, child.key);
        error.numeric_id(*value.numeric_id).field_path("$.value.numericId");
        return error;
    }
    if (pose.position.x != 0 || pose.position.y != 0 || pose.position.z != 0 || pose.yaw_radians != 0 ||
        pose.scale != 1) {
        refusal error(reason::prefab_placement_transform_duplicated);
        with_child(error, child.key);
        error.field_path("$.localTransform");
        return error;
    }
    if (auto error = check_pose({{value.x, value.y.value_or(0), value.z}, value.yaw, value.scale}))
        return error;
    const auto asset = value.asset_id.value_or(std::string_view{});
    if (blank(asset))
        return required_text(asset);
    if (blank(value.kind))
        return required_text(value.kind);
    if (std::ranges::any_of(value.tags, [](auto tag) { return tag.data() == nullptr; })) {
        refusal error(reason::schema_value_required);
        with_child(error, child.key);
        error.field_path("$.value.tags");
        return error;
    }
    return std::nullopt;
}

[[nodiscard]] std::optional<refusal> check_surface(const prefab_surface_child& value, const prefab_child_key& key) {
    constexpr auto order = [](patch_key_view a, patch_key_view b) noexcept { return key_compare(a, b) < 0; };
    std::set<patch_key_view, decltype(order)> patches(order);
    for (std::size_t i = 0; i < value.patches.size(); ++i) {
        const auto patch = value.patches[i].data().key;
        if (!patches.insert(patch).second) {
            refusal error(reason::identity_duplicate);
            error.patch(patch)
                .surface_id(patch.surface_id)
                .subject_kind("surface patch")
                .index(static_cast<std::int32_t>(i));
            return error;
        }
    }
    for (const auto& patch : value.patches) {
        const auto& data = patch.data();
        const bool foreign = data.key.surface_id != value.surface.id;
        if (foreign || !data.records.empty()) {
            refusal error(foreign ? reason::authored_ownership_mismatch : reason::schema_array_length_mismatch);
            with_child(error, key);
            error.surface_id(value.surface.id).patch(data.key).field_path(foreign ? "$.key.surfaceId" : "$.records");
            if (!foreign)
                error.actual_count(static_cast<std::int64_t>(data.records.size())).expected_count(0);
            return error;
        }
        auto encoded = encode_surface_patch(patch);
        if (auto* error = std::get_if<refusal>(&encoded))
            return std::move(*error);
    }
    return std::nullopt;
}

[[nodiscard]] std::optional<refusal> check_record(const prefab_record_child& value,
                                                  const prefab_child_key& key) noexcept {
    const auto& record = value.envelope.data().records.front();
    if (const auto* prism = std::get_if<prism_domain>(&record.value); prism && prism->instance_id != "") {
        refusal error(reason::authored_ownership_mismatch);
        with_child(error, key);
        error.record_id(record.id).field_path("$.value.instanceId");
        if (prism->instance_id)
            error.instance_id(*prism->instance_id);
        return error;
    }
    return std::nullopt;
}

struct child_rules {
    const prefab_child& child;

    std::optional<refusal> operator()(const prefab_placement& value) const noexcept {
        return check_placement(value, child);
    }
    std::optional<refusal> operator()(const prefab_surface_child& value) const {
        return check_surface(value, child.key);
    }
    std::optional<refusal> operator()(const prefab_record_child& value) const noexcept {
        return check_record(value, child.key);
    }
    std::optional<refusal> operator()(std::string_view value) const noexcept {
        if (blank(value))
            return required_text(value);
        return std::nullopt;
    }
    std::optional<refusal> operator()(const prefab_medium_child&) const noexcept { return std::nullopt; }
    std::optional<refusal> operator()(const prefab_water_child&) const noexcept { return std::nullopt; }
    std::optional<refusal> operator()(const prefab_light& value) const noexcept { return validate_light(value); }
    std::optional<refusal> operator()(const prefab_roof_link& value) const noexcept {
        return validate_roof_link(value);
    }
    std::optional<refusal> operator()(const prefab_roof_group& value) const noexcept {
        return validate_roof_group(value);
    }
    std::optional<refusal> operator()(const prefab_marker&) const noexcept { return std::nullopt; }
};

} // namespace

std::optional<prefab_child_refusal> validate_prefab_child(const prefab_child& child) noexcept {
    try {
        const fp::FpScope scope;
        if (auto error = check_key(child.key))
            return std::move(*error);
        if (auto error = check_pose(child.local_transform, &child.key))
            return std::move(*error);
        if (auto error = check_required_members(child))
            return std::move(*error);
        const auto identity = std::visit(payload_identity{child.key}, child.value);
        if (identity.kind != child.key.kind || identity.key != child.key.key) {
            refusal error(reason::prefab_payload_id_mismatch);
            with_child(error, child.key);
            error.child_kind(identity.kind).subject_kind(identity.kind).field_path("$.key");
            with_text(error, identity.key);
            return error;
        }
        if (const auto* marker = std::get_if<prefab_marker>(&child.value)) {
            if (auto findings = validate_marker(*marker))
                return std::move(*findings);
        } else if (auto error = std::visit(child_rules{child}, child.value)) {
            return std::move(*error);
        }
        return std::nullopt;
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const std::bad_variant_access&) {
        refusal error(reason::operation_kind_unsupported);
        with_child(error, child.key);
        return error;
    }
}

std::optional<refusal> validate_prefab_slot_targets(const prefab_child& child) noexcept {
    for (const auto& slot : child.references)
        if (auto error = validate_prefab_reference(slot.target))
            return error;
    return std::nullopt;
}

} // namespace khaoz::worlddata::map
