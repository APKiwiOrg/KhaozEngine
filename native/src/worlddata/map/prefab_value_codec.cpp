#include "prefab_value_codec.hpp"

#include "map_root.hpp"
#include "patch_limits.hpp"
#include "patch_write.hpp"

#include <algorithm>
#include <array>

namespace khaoz::worlddata::map::prefab_wire {
namespace {

constexpr patch_key_view envelope_key{"prefab-codec", 0, 0};
constexpr std::string_view envelope_prefix =
    R"({"key":{"surfaceId":"prefab-codec","slotX":"0","slotZ":"0"},"cellMinX":0,"cellMinZ":0,"width":1,"depth":1,"heights":"AAAAAAAAAAAAAAAAAAAAAA==","cells":"AAAAAAAAAAA=","presence":"AAAAAAAAAAA=","cornerDependencies":[],"edgeSubdivisions":[],"records":[)";

// The decoder has this limit too, but it would get a copy of any size first.
void require_patch_size(const json_value& value, std::size_t around) {
    if (const auto refused = check_patch_encoded_size(static_cast<std::size_t>(value.compact_size()) + around))
        reject(*refused);
}

surface_patch decode(std::string_view bytes, const patch_key_view& key) {
    auto result = decode_surface_patch(bytes, key);
    if (const auto* error = std::get_if<patch_error>(&result))
        reject(error->first);
    return std::get<surface_patch>(std::move(result));
}

std::string encode(const surface_patch& value) {
    auto result = encode_surface_patch(value);
    if (const auto* error = std::get_if<refusal>(&result))
        reject(*error);
    return std::get<std::string>(std::move(result));
}

} // namespace

patch_key_view converter<patch_key_view>::read(dto_reading& reading, const json_value& value,
                                               std::string_view /*path*/) {
    auto key = patch_key_of(value);
    return {reading.strings.intern(std::move(key.surface_id)), key.slot_x, key.slot_z};
}

void converter<patch_key_view>::write(form_writer& out, const patch_key_view& value) {
    out.object({{"surfaceId", [&] { out.text(value.surface_id); }},
                {"slotX", [&] { with_signed_decimal(value.slot_x, [&](std::string_view text) { out.text(text); }); }},
                {"slotZ", [&] { with_signed_decimal(value.slot_z, [&](std::string_view text) { out.text(text); }); }}});
}

lattice_unit converter<lattice_unit>::read(dto_reading&, const json_value& value, std::string_view) {
    const auto unit = rational_of(value);
    return {unit.numerator, unit.denominator};
}

void converter<lattice_unit>::write(form_writer& out, const lattice_unit& value) {
    out.object({{"numerator", [&] { out.integer(value.numerator); }},
                {"denominator", [&] { out.integer(value.denominator); }}});
}

surface_patch converter<surface_patch>::read(dto_reading& reading, const json_value& value, std::string_view path) {
    if (value.kind() != json_kind::object)
        refuse_value(path);
    constexpr std::array<std::string_view, 1> names{"key"};
    const object_fields fields(value, names);
    if (!fields.has(0))
        refuse_unreadable();
    const auto key = patch_key_of(fields[0]);
    require_patch_size(value, 0);
    std::string bytes;
    form_writer writer(reading.scope, bytes, member_order::written);
    writer.copy(value);
    return decode(bytes, {key.surface_id, key.slot_x, key.slot_z});
}

void converter<surface_patch>::write(form_writer& out, const surface_patch& value) {
    if (out.measuring())
        out.encoded_size(patch_wire::measure_patch(out.scope(), value));
    else
        out.encoded(encode(value));
}

surface_patch read_prefab_record(dto_reading& reading, const json_value& value) {
    constexpr std::string_view envelope_end = "]}";
    require_patch_size(value, envelope_prefix.size() + envelope_end.size());
    std::string bytes(envelope_prefix);
    form_writer writer(reading.scope, bytes, member_order::written);
    writer.copy(value);
    bytes += envelope_end;
    return decode(bytes, envelope_key);
}

void write_prefab_record(form_writer& out, const surface_patch& envelope) {
    if (out.measuring()) {
        out.encoded_size(patch_wire::measure_record(out.scope(), envelope));
        return;
    }
    const auto bytes = encode(envelope);
    constexpr std::array<std::string_view, 1> names{"records"};
    const object_fields fields(json_value::document(bytes), names);
    fields[0].for_each_element([&](std::size_t, const json_value& value) { out.copy(value); });
}

void write_prefab_patches(form_writer& out, const std::vector<surface_patch>& patches) {
    const auto order = stable_row_order(std::span(patches), [](const auto& left, const auto& right) {
        return key_compare(left.data().key, right.data().key);
    });
    out.array([&] {
        for (const auto* patch : order)
            converter<surface_patch>::write(out, *patch);
    });
}

void require_paint_priority(const prefab_surface& surface) {
    if (surface.paint_priority != 0 && surface.role != "PaintOverride")
        reject(refusal(reason::surface_paint_priority_misplaced)
                   .field_path("PaintPriority")
                   .surface_id(surface.id)
                   .actual_integer(surface.paint_priority));
}

std::string_view surface_role(const json_value& value, std::string_view path) {
    constexpr std::array<std::string_view, 3> names{"SupportFloor", "Ceiling", "PaintOverride"};
    return exact_enum(value, names, "MapSurfaceRole", path);
}

std::string_view presence_policy(const json_value& value, std::string_view path) {
    constexpr std::array<std::string_view, 2> names{"Native", "LegacyTileWorld"};
    return exact_enum(value, names, "MapPresencePolicy", path);
}

std::string_view row_direction_name(const json_value& value, std::string_view path) {
    constexpr std::array<std::string_view, 2> names{"PositiveZ", "NegativeZ"};
    return exact_enum(value, names, "MapRowDirection", path);
}

std::string_view height_datum(const json_value& value, std::string_view path) {
    constexpr std::array<std::string_view, 1> names{"WorldY0"};
    return exact_enum(value, names, "MapHeightDatum", path);
}

std::string_view support_kind(const json_value& value, std::string_view path) {
    constexpr std::array<std::string_view, 2> names{"Surface", "Space"};
    return exact_enum(value, names, "MapSupportBindingKind", path);
}

} // namespace khaoz::worlddata::map::prefab_wire
