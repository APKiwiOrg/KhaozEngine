#include "building_codec.hpp"

#include <array>
#include <cmath>

namespace khaoz::worlddata::map::prefab_wire {
namespace {

constexpr std::array<std::string_view, 3> components{"x", "y", "z"};

float finite_component(dto_reading& reading, const json_value& value, std::string_view path) {
    if (value.kind() != json_kind::number)
        reject(refusal(reason::schema_value_required).field_path(path));
    float result{};
    if (json::parse_number(reading.scope, value.number(), result) != json::number_status::parsed)
        reject(refusal(reason::schema_value_required).field_path(path));
    if (!std::isfinite(result))
        reject(refusal(reason::value_nonfinite).field_path(path).actual_number(result));
    return result;
}

std::string_view binding_text(dto_reading& reading, const json_value& value, std::string_view path) {
    if (value.kind() != json_kind::string)
        reject(refusal(reason::schema_value_required).field_path(path));
    return reading.strings.intern(readable_text(value.string()));
}

} // namespace

prefab_vector converter<prefab_vector>::read(dto_reading& reading, const json_value& value, std::string_view /*path*/) {
    if (value.kind() != json_kind::object)
        reject(refusal(reason::schema_object_required).field_path("$"));
    constexpr std::array slots{&prefab_vector::x, &prefab_vector::y, &prefab_vector::z};
    std::array<bool, slots.size()> seen{};
    prefab_vector result{};
    value.for_each_member([&](const raw_text& raw, const json_value& field) {
        const auto name = readable_text(raw);
        const auto at = member_path("$", name);
        const auto index = static_cast<std::size_t>(std::ranges::find(components, name) - components.begin());
        if (index == components.size() || seen[index])
            reject(refusal(index == components.size() ? reason::schema_member_unknown : reason::schema_member_duplicate)
                       .field_path(std::string_view(at)));
        result.*slots[index] = finite_component(reading, field, at);
        seen[index] = true;
    });
    for (std::size_t i = 0; i < components.size(); ++i)
        if (!seen[i])
            reject(
                refusal(reason::schema_member_missing).field_path(std::string_view(member_path("$", components[i]))));
    return result;
}

void converter<prefab_vector>::write(form_writer& out, const prefab_vector& value) {
    out.object({{"x", [&] { out.number(value.x); }}, {"y", [&] { out.number(value.y); }}, {"z", [&] {
                                                                                               out.number(value.z);
                                                                                           }}});
}

prefab_marker_binding converter<prefab_marker_binding>::read(dto_reading& reading, const json_value& value,
                                                             std::string_view /*path*/) {
    constexpr std::array<std::string_view, 5> names{"kind", "spaceId", "referenceY", "searchBelow", "searchAbove"};
    constexpr std::array<std::string_view, 2> surface_names{"kind", "surfaceId"};
    constexpr std::array<std::string_view, 2> kinds{"Surface", "Space"};
    if (value.kind() != json_kind::object)
        reject(refusal(reason::schema_object_required).field_path("$"));
    const object_fields fields(value, names);
    fields.require(0, "$");
    if (fields[0].kind() != json_kind::string)
        reject(refusal(reason::schema_value_required).field_path("$.kind"));
    const auto kind = readable_text(fields[0].string());
    const auto found = std::ranges::find(kinds, kind);
    if (found == kinds.end())
        reject(refusal(reason::schema_enum_unsupported)
                   .field_path("$.kind")
                   .enum_type("MapSupportBindingKind")
                   .actual_text(std::string_view(kind)));
    const bool surface = found == kinds.begin();
    const std::span<const std::string_view> admitted =
        surface ? std::span<const std::string_view>(surface_names) : std::span<const std::string_view>(names);
    value.for_each_member([&](const raw_text& raw, const json_value& field) {
        const auto name = readable_text(raw);
        if (std::ranges::find(admitted, name) == admitted.end())
            reject(refusal(reason::schema_member_unknown).field_path(std::string_view(member_path("$", name))));
        if (field.kind() == json_kind::null)
            reject(refusal(reason::schema_member_null).field_path(std::string_view(member_path("$", name))));
    });
    if (surface) {
        const object_fields surface_fields(value, surface_names);
        surface_fields.require(1, "$");
        return {*found, binding_text(reading, surface_fields[1], "$.surfaceId"), 0, 0, 0};
    }
    for (std::size_t i = 1; i < names.size(); ++i)
        fields.require(i, "$");
    return {*found, binding_text(reading, fields[1], "$.spaceId"), finite_component(reading, fields[2], "$.referenceY"),
            finite_component(reading, fields[3], "$.searchBelow"),
            finite_component(reading, fields[4], "$.searchAbove")};
}

void converter<prefab_marker_binding>::write(form_writer& out, const prefab_marker_binding& value) {
    if (value.kind == "Surface") {
        out.object({{"kind", [&] { out.text(value.kind); }}, {"surfaceId", [&] { out.text(value.id); }}});
    } else {
        out.object({{"kind", [&] { out.text(value.kind); }},
                    {"spaceId", [&] { out.text(value.id); }},
                    {"referenceY", [&] { out.number(value.reference_y); }},
                    {"searchBelow", [&] { out.number(value.search_below); }},
                    {"searchAbove", [&] { out.number(value.search_above); }}});
    }
}

std::string_view reference_scope(const json_value& value, std::string_view path) {
    constexpr std::array<std::string_view, 2> names{"Local", "World"};
    return exact_enum(value, names, "MapPrefabReferenceScope", path);
}

std::string_view shadow_kind(const json_value& value, std::string_view path) {
    constexpr std::array<std::string_view, 3> names{"None", "NearSphere", "FixtureBox"};
    return exact_enum(value, names, "MapLightShadowExclusionKind", path);
}

std::string_view height_mode(const json_value& value, std::string_view path) {
    constexpr std::array<std::string_view, 2> names{"Explicit", "Support"};
    return exact_enum(value, names, "MapMarkerHeightMode", path);
}

} // namespace khaoz::worlddata::map::prefab_wire
