#include "support_payload.hpp"

#include "ground_shape.hpp"
#include "map_write.hpp"
#include "payload_reading.hpp"
#include "prefab_slots.hpp"
#include "prefab_value_codec.hpp"

#include "common/fp_scope.hpp"

#include <array>
#include <map>
#include <set>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;
using prefab_wire::read_dto;
using prefab_wire::require_dto;
using prefab_wire::write_dto;

constexpr std::array<std::string_view, 6> support_fields{payload_schema_member, "payloadVersion", "surfaces", "patches",
                                                         "references",          "space"};
constexpr auto slot_order = [](const prefab_reference_slot& row) { return std::array{row.path}; };

struct patch_key_less {
    bool operator()(patch_key_view a, patch_key_view b) const noexcept { return key_compare(a, b) < 0; }
};

template <typename T>
T read_member(prefab_wire::dto_reading& reading, const json_value& value, std::string_view path,
              const prefab_wire::limits& limits) {
    prefab_wire::preflight_payload(value, limits);
    require_dto<T>(value, path);
    return read_dto<T>(reading, value, "$");
}

void check_members(const json_value& root) {
    std::array<bool, support_fields.size()> seen{};
    root.for_each_member([&](const raw_text& raw, const json_value&) {
        const auto name = readable_text(raw);
        const auto at = static_cast<std::size_t>(std::ranges::find(support_fields, name) - support_fields.begin());
        if (at == seen.size() || std::exchange(seen[at], true))
            reject(refusal(at == seen.size() ? reason::schema_member_unknown : reason::schema_member_duplicate)
                       .field_path(std::string_view(member_path("$", name))));
    });
    for (std::size_t i = 0; i + 1 < support_fields.size(); ++i)
        if (!seen[i])
            reject(refusal(reason::schema_member_missing)
                       .field_path(std::string_view(member_path("$", support_fields[i]))));
}

ground_surface ground_of(const prefab_surface& surface) {
    const auto rows =
        surface.frame.row_direction == "NegativeZ" ? row_direction::negative_z : row_direction::positive_z;
    return {surface.id, {{surface.frame.cell_unit, surface.frame.height_unit, rows}, 0}, 0, 0, surface.paint_priority};
}

void check_support_floor(const prefab_surface& surface, std::int32_t index) {
    const bool bad_role = surface.role != "SupportFloor";
    if (bad_role || surface.presence_policy != "Native") {
        const auto actual = bad_role && surface.role == "PaintOverride" ? 2 : 1;
        reject(refusal(reason::surface_support_role_invalid)
                   .field_path(indexed_path("$.surfaces", index, bad_role ? ".role" : ".presencePolicy"))
                   .surface_id(surface.id)
                   .index(index)
                   .enum_type(bad_role ? "MapSurfaceRole" : "MapPresencePolicy")
                   .actual_integer(actual));
    }
    if (const auto error = check_frame(ground_of(surface).frame))
        reject(*error);
}

void check_patches(const std::vector<surface_patch>& patches) {
    std::set<patch_key_view, patch_key_less> keys;
    for (const auto& patch : patches)
        if (!keys.insert(patch.data().key).second)
            reject(refusal(reason::identity_duplicate)
                       .field_path("$.patches")
                       .patch(patch.data().key)
                       .subject_kind("support resource patch"));
}

struct support_targets {
    std::map<std::string_view, const prefab_surface*, ordinal_less> surfaces;
    std::map<std::string_view, patch_key_view, ordinal_less> records;
    std::set<patch_key_view, patch_key_less> patches;

    prefab_slot_targets view() const noexcept {
        return {
            this,
            [](const void* context, prefab_child_key key) noexcept {
                const auto& table = *static_cast<const support_targets*>(context);
                return (key.kind == "Surface" && table.surfaces.contains(key.key)) ||
                       (key.kind == "Record" && table.records.contains(key.key));
            },
            [](const void* context, patch_key_view key) noexcept {
                return static_cast<const support_targets*>(context)->patches.contains(key);
            },
            [](const void* context, std::string_view id) noexcept -> std::optional<patch_key_view> {
                const auto& records = static_cast<const support_targets*>(context)->records;
                const auto found = records.find(id);
                return found == records.end() ? std::nullopt : std::optional(found->second);
            },
        };
    }
};

prefab_reference read_slot_target(prefab_wire::dto_reading& reading, const json_value& target, std::string_view path) {
    prefab_reference value{};
    if (target.kind() == json_kind::null)
        return value;
    const auto& [scope_field, kind_field, id_field] = prefab_wire::dto<prefab_reference>::fields;
    prefab_wire::read_fields(target, path, [&](std::string_view name, const json_value& member, std::string_view at) {
        if (name == scope_field.name)
            value.scope = prefab_wire::read_dto_field(reading, member, at, scope_field);
        else if (name == kind_field.name)
            value.kind = prefab_wire::read_dto_field(reading, member, at, kind_field);
        else if (name == id_field.name)
            value.id = read_dto<std::optional<std::string_view>>(reading, member, at).value_or(std::string_view{});
        else
            return false;
        return true;
    });
    return value;
}

std::vector<prefab_reference_slot> read_slots(prefab_wire::dto_reading& reading, const json_value& value) {
    if (value.kind() == json_kind::null)
        reject(refusal(reason::schema_value_required).field_path("$"));
    require_dto<std::vector<prefab_reference_slot>>(value, "$.references");
    return prefab_wire::list(value, "$", [&](const json_value& item, std::string_view path) {
        prefab_reference_slot slot{};
        if (item.kind() == json_kind::null)
            return slot;
        prefab_wire::read_fields(item, path, [&](std::string_view name, const json_value& member, std::string_view at) {
            if (name == "path")
                slot.path = read_dto<std::optional<std::string_view>>(reading, member, at).value_or(std::string_view{});
            else if (name == "target")
                slot.target = read_slot_target(reading, member, at);
            else
                return false;
            return true;
        });
        return slot;
    });
}

void validate_support(const support_payload& value, bool has_version, std::string_view resource_id) {
    if (value.payload_version != 1) {
        auto error = refusal(has_version ? reason::schema_payload_version_unsupported : reason::schema_value_required);
        error.field_path("$.payloadVersion").supported_versions(1);
        if (has_version)
            error.actual_version(value.payload_version);
        reject(error);
    }
    support_targets targets;
    for (std::size_t i = 0; i < value.surfaces.size(); ++i) {
        const auto& surface = value.surfaces[i];
        const auto index = static_cast<std::int32_t>(i);
        const bool empty = blank(surface.id);
        if (empty || !targets.surfaces.emplace(surface.id, &surface).second)
            reject(refusal(empty ? reason::schema_value_required : reason::identity_duplicate)
                       .field_path(indexed_path("$.surfaces", index, ".id"))
                       .surface_id(surface.id)
                       .index(index));
        check_support_floor(surface, index);
    }
    const auto ordered = stable_row_order(std::span(value.patches), [](const auto& left, const auto& right) {
        return key_compare(left.data().key, right.data().key);
    });
    for (const auto* patch : ordered) {
        const auto key = patch->data().key;
        const auto found = targets.surfaces.find(key.surface_id);
        if (found == targets.surfaces.end())
            reject(refusal(reason::reference_missing)
                       .field_path("$.patches")
                       .patch(key)
                       .expected_patch(key)
                       .surface_id(key.surface_id));
        if (const auto encoded = encode_surface_patch(*patch); std::holds_alternative<refusal>(encoded))
            reject(std::get<refusal>(encoded));
        const auto ground = validate_ground(ground_of(*found->second), *patch);
        if (const auto* error = std::get_if<refusal>(&ground))
            reject(*error);
        const auto compiled = compile_ground(std::get<validated_ground>(ground));
        if (const auto* error = std::get_if<refusal>(&compiled))
            reject(*error);
        targets.patches.insert(key);
        for (const auto& record : patch->data().records)
            if (!targets.records.try_emplace(record.id, key).second)
                reject(refusal(reason::identity_duplicate)
                           .record_id(record.id)
                           .entity_id(record.id)
                           .patch(key)
                           .subject_kind("support resource record"));
    }
    if (auto error = validate_support_slots(value.references, targets.view(), value.surfaces, value.patches,
                                            value.space, resource_id))
        reject(*error);
}

void write_support(form_writer& out, const support_payload& value) {
    std::vector<form_writer::member> members{
        {payload_schema_member, [&] { out.text(support_schema); }},
        {"payloadVersion", [&] { out.integer(value.payload_version); }},
        {"surfaces", [&] { prefab_wire::write_dto_sorted<prefab_surface, prefab_wire::by_id>(out, value.surfaces); }},
        {"patches", [&] { prefab_wire::write_prefab_patches(out, value.patches); }},
    };
    if (value.space)
        members.push_back({"space", [&] { write_dto(out, value.space); }});
    members.push_back({"references", [&] {
                           prefab_wire::write_dto_sorted<prefab_reference_slot, slot_order>(out, value.references);
                       }});
    out.object(std::move(members));
}

} // namespace

payload_result<support_payload> read_support_payload(payload_source source, payload_claim claim,
                                                     const prefab_wire::limits& limits, payload_form form) noexcept {
    if (claim == payload_claim::detect && !carries_typed_payload(source.bytes))
        return opaque_payload{};
    return payload_reading::read<support_payload>(
        source, limits.payload_bytes, payload_budget::support,
        [&](prefab_wire::texts& strings, support_payload& value, std::string& canonical) {
            const payload_reading input(source.bytes);
            if (input.root.kind() != json_kind::object)
                reject(refusal(reason::schema_object_required).field_path("$"));
            require_typed_schema(input.root, support_schema);
            check_members(input.root);
            const prefab_wire::object_fields fields(input.root, support_fields);
            prefab_wire::preflight_payload(input.root, limits);
            const fp::FpScope scope;
            prefab_wire::dto_reading reading{scope, strings};
            const bool has_version =
                fields[1].kind() == json_kind::number && parse_integer(fields[1].number(), value.payload_version);
            if (!has_version)
                value.payload_version = 0;
            value.surfaces = read_member<std::vector<prefab_surface>>(reading, fields[2], "$.surfaces", limits);
            value.patches = read_member<std::vector<surface_patch>>(reading, fields[3], "$.patches", limits);
            check_patches(value.patches);
            if (fields.has(5))
                value.space = read_member<record_ref>(reading, fields[5], "$.space", limits);
            value.references = read_slots(reading, fields[4]);
            validate_support(value, has_version, source.resource_id);
            if (form == payload_form::omit)
                return;
            write_payload_file(scope, canonical, source.bytes.size(), payload_budget::support,
                               [&](form_writer& out) { write_support(out, value); });
        });
}

} // namespace khaoz::worlddata::map
