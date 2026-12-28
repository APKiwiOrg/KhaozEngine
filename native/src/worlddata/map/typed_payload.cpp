#include "payload_reading.hpp"

#include "building_codec.hpp"

#include "common/fp_scope.hpp"

#include <array>
#include <charconv>
#include <cmath>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

bool matches_ascii(raw_text text, std::string_view expected_text) noexcept {
    if (text.fault != json::text_fault::none)
        return false;
    auto raw = text.raw;
    if (!text.escaped)
        return raw == expected_text;
    for (const char expected : expected_text) {
        if (raw.empty())
            return false;
        if (raw.front() == expected) {
            raw.remove_prefix(1);
            continue;
        }
        if (expected == '/' && raw.starts_with("\\/")) {
            raw.remove_prefix(2);
            continue;
        }
        if (raw.size() < 6 || !raw.starts_with("\\u"))
            return false;
        unsigned int code{};
        const auto parsed = std::from_chars(raw.data() + 2, raw.data() + 6, code, 16);
        if (parsed.ec != std::errc{} || parsed.ptr != raw.data() + 6 || code != static_cast<unsigned int>(expected))
            return false;
        raw.remove_prefix(6);
    }
    return raw.empty();
}

[[nodiscard]] bool finite(prefab_vector value) noexcept {
    return std::isfinite(value.x) && std::isfinite(value.y) && std::isfinite(value.z);
}

void validate_vector(prefab_vector value, std::string_view field) {
    if (finite(value))
        return;
    const std::array parts{value.x, value.y, value.z};
    constexpr std::array<std::string_view, 3> axes{".x", ".y", ".z"};
    for (std::size_t i = 0; i < parts.size(); ++i)
        if (!std::isfinite(parts[i]))
            reject(refusal(reason::value_nonfinite)
                       .field_path(std::string_view(std::string(field).append(axes[i])))
                       .actual_number(parts[i]));
}

[[noreturn]] void refuse_shadow(reason code, std::int64_t kind) {
    reject(refusal(code).field_path("ShadowExclusion").enum_type("MapLightShadowExclusionKind").actual_integer(kind));
}

void validate_exclusion(const prefab_shadow_exclusion& value, bool has_owner) {
    if (value.kind == "None") {
        if (value.radius || value.min || value.max || value.margin)
            refuse_shadow(reason::authored_value_mismatch, 0);
    } else if (value.kind == "NearSphere") {
        if (!value.radius)
            refuse_shadow(reason::schema_value_required, 1);
        if (!std::isfinite(*value.radius))
            refuse_shadow(reason::value_nonfinite, 1);
        if (*value.radius < 0 || value.min || value.max || value.margin)
            refuse_shadow(reason::value_outside_range, 1);
    } else {
        if (!has_owner)
            refuse_shadow(reason::reference_missing, 2);
        if (value.radius || !value.min || !value.max || !value.margin || !finite(*value.min) || !finite(*value.max) ||
            value.min->x >= value.max->x || value.min->y >= value.max->y || value.min->z >= value.max->z ||
            !std::isfinite(*value.margin) || *value.margin < 0)
            refuse_shadow(reason::bounds_invalid, 2);
    }
}

void validate_light(const prefab_light& value) {
    if (value.payload_version != 1)
        reject(refusal(reason::schema_payload_version_unsupported)
                   .field_path("$.payloadVersion")
                   .actual_version(value.payload_version)
                   .supported_versions(1)
                   .entity_id(value.id));
    if (blank(value.id))
        reject(refusal(reason::schema_value_required).field_path("$.id").entity_id(value.id));
    validate_vector(value.position, "$.position");
    validate_vector(value.colour, "$.colour");
    const bool bad_intensity = !std::isfinite(value.intensity) || value.intensity < 0;
    if (bad_intensity || !std::isfinite(value.radius) || value.radius <= 0) {
        const auto number = bad_intensity ? value.intensity : value.radius;
        auto error = refusal(std::isfinite(number) ? reason::value_outside_range : reason::value_nonfinite);
        error.field_path(bad_intensity ? "$.intensity" : "$.radius").entity_id(value.id).actual_number(number);
        if (std::isfinite(number))
            error.minimum_number(0);
        reject(error);
    }
    constexpr std::array<std::string_view, 3> channels{"$.colour.x", "$.colour.y", "$.colour.z"};
    const std::array colour{value.colour.x, value.colour.y, value.colour.z};
    for (std::size_t i = 0; i < colour.size(); ++i)
        if (colour[i] < 0)
            reject(refusal(reason::value_outside_range)
                       .field_path(channels[i])
                       .entity_id(value.id)
                       .actual_number(colour[i])
                       .minimum_number(0));
    if (value.owner) {
        if (blank(value.owner->id))
            reject(refusal(reason::schema_value_required)
                       .field_path("$.owner.id")
                       .entity_id(value.owner->id)
                       .child_kind(value.owner->kind));
        if (value.owner->kind != "Placement")
            reject(refusal(reason::authored_reference_kind_invalid)
                       .field_path("$.owner.kind")
                       .entity_id(value.owner->id)
                       .child_kind(value.owner->kind)
                       .subject_kind("light owner"));
    }
    if (value.shadow_exclusion)
        validate_exclusion(*value.shadow_exclusion, value.owner.has_value());
    if (value.owner && (value.owner->scope != "Local" || value.owner->id != "$owner"))
        reject(refusal(reason::prefab_light_owner_invalid).field_path("$.owner"));
}

} // namespace

bool carries_typed_payload(std::string_view bytes) noexcept {
    try {
        json::token_reader reader(bytes, {.strict = true});
        if (reader.read() != json::token::start_object || reader.read() != json::token::name)
            return false;
        return matches_ascii({reader.text(), reader.escaped(), reader.fault()}, payload_schema_member);
    } catch (const json::read_error&) {
        return false;
    }
}

void require_typed_schema(const json_value& root, std::string_view schema) {
    if (root.kind() != json_kind::object)
        reject(refusal(reason::schema_object_required).field_path("$").expected_schema(schema));
    json_children members(root);
    const auto first = members.next();
    if (!first || !first->name || !matches_ascii(*first->name, payload_schema_member) ||
        first->value.kind() != json_kind::string || !matches_ascii(first->value.string(), schema))
        reject(refusal(reason::schema_value_required).field_path("$.resourceSchema").expected_schema(schema));
}

payload_result<prefab_light> read_light_payload(payload_source source, payload_claim claim,
                                                const prefab_wire::limits& limits) noexcept {
    if (claim == payload_claim::detect && !carries_typed_payload(source.bytes))
        return opaque_payload{};
    return payload_reading::read<prefab_light>(
        source, limits.payload_bytes, payload_budget::prefab,
        [&](prefab_wire::texts& strings, prefab_light& light, std::string& canonical) {
            const payload_reading input(source.bytes);
            require_typed_schema(input.root, light_schema);
            const auto body = input.root.object_tail();
            prefab_wire::require_payload_bytes(body.compact_size(), prefab_wire::max_prefab_payload_bytes);
            prefab_wire::preflight_payload(body, limits);
            prefab_wire::require_dto<prefab_light>(body, "$");
            const fp::FpScope scope;
            prefab_wire::dto_reading reading{scope, strings};
            light = prefab_wire::read_dto<prefab_light>(reading, body, "$");
            validate_light(light);
            write_payload_file(scope, canonical, source.bytes.size(), payload_budget::prefab, [&](form_writer& out) {
                std::vector<form_writer::member> members{{payload_schema_member, [&] { out.text(light_schema); }}};
                prefab_wire::append_dto_members(out, light, members);
                out.object(std::move(members));
            });
        });
}

} // namespace khaoz::worlddata::map
