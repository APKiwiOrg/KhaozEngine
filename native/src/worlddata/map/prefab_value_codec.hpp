#pragma once

#include "building_codec.hpp"
#include "prefab_records.hpp"

namespace khaoz::worlddata::map::prefab_wire {

template <> struct converter<effective_transform> {
    static effective_transform read(dto_reading& reading, const json_value& value, std::string_view path) {
        return read_effective_transform(reading.scope, value, path);
    }
    static void write(form_writer& out, const effective_transform& value) { write_effective_transform(out, value); }
};

template <> struct converter<patch_key_view> {
    static patch_key_view read(dto_reading& reading, const json_value& value, std::string_view path);
    static void write(form_writer& out, const patch_key_view& value);
};

template <> struct converter<lattice_unit> {
    static lattice_unit read(dto_reading& reading, const json_value& value, std::string_view path);
    static void write(form_writer& out, const lattice_unit& value);
};

template <> struct converter<surface_patch> {
    static surface_patch read(dto_reading& reading, const json_value& value, std::string_view path);
    static void write(form_writer& out, const surface_patch& value);
};

[[nodiscard]] surface_patch read_prefab_record(dto_reading& reading, const json_value& value);
void write_prefab_record(form_writer& out, const surface_patch& envelope);
void write_prefab_patches(form_writer& out, const std::vector<surface_patch>& patches);
void require_paint_priority(const prefab_surface& surface);

[[nodiscard]] std::string_view surface_role(const json_value& value, std::string_view path);
[[nodiscard]] std::string_view presence_policy(const json_value& value, std::string_view path);
[[nodiscard]] std::string_view row_direction_name(const json_value& value, std::string_view path);
[[nodiscard]] std::string_view height_datum(const json_value& value, std::string_view path);
[[nodiscard]] std::string_view support_kind(const json_value& value, std::string_view path);

template <> struct dto<prefab_child_key> {
    static void before_write(const form_writer& out) {
        // System.Text.Json checks the enum converter's depth under its CLR property name.
        if (out.depth() >= json::default_json_depth - 1)
            reject(refusal(reason::schema_malformed).field_path("$.Kind"));
    }

    static constexpr auto fields = std::tuple{
        dto_field{"kind", &prefab_child_key::kind, false, omit_member::never, &child_kind},
        dto_field{"key", &prefab_child_key::key, false},
    };
};

template <> struct dto<prefab_transform> {
    static constexpr auto fields = std::tuple{
        dto_field{"position", &prefab_transform::position, false},
        dto_field{"yawRadians", &prefab_transform::yaw_radians, false},
        dto_field{"scale", &prefab_transform::scale, false},
    };
};

template <> struct dto<prefab_reference_slot> {
    static constexpr auto fields = std::tuple{
        dto_field{"path", &prefab_reference_slot::path},
        dto_field{"target", &prefab_reference_slot::target},
    };
};

template <> struct dto<record_ref> {
    static constexpr auto fields = std::tuple{
        dto_field{"id", &record_ref::id},
        dto_field{"anchor", &record_ref::anchor},
    };
};

template <> struct dto<prefab_placement_binding> {
    static constexpr auto fields = std::tuple{
        dto_field{"kind", &prefab_placement_binding::kind, true, omit_member::never, &support_kind},
        dto_field{"surfaceId", &prefab_placement_binding::surface_id},
        dto_field{"spaceId", &prefab_placement_binding::space_id},
        dto_field{"referenceY", &prefab_placement_binding::reference_y},
        dto_field{"searchBelow", &prefab_placement_binding::search_below},
        dto_field{"searchAbove", &prefab_placement_binding::search_above},
    };
};

template <> struct dto<prefab_placement> {
    static constexpr auto fields = std::tuple{
        dto_field{"id", &prefab_placement::id, false},
        dto_field{"kind", &prefab_placement::kind, false},
        dto_field{"x", &prefab_placement::x, false},
        dto_field{"z", &prefab_placement::z, false},
        dto_field{"y", &prefab_placement::y, false, omit_member::absent},
        dto_field{"yaw", &prefab_placement::yaw, false},
        dto_field{"scale", &prefab_placement::scale, false},
        dto_field{"tags", &prefab_placement::tags, false},
        dto_field{"supportBinding", &prefab_placement::support_binding, false, omit_member::absent},
        dto_field<prefab_placement, std::optional<std::int64_t>>{
            "numericId", &prefab_placement::numeric_id, false, omit_member::absent, nullptr,
            +[](form_writer& out, const std::optional<std::int64_t>& id) {
                if (id)
                    with_signed_decimal(*id, [&](std::string_view text) { out.text(text); });
                else
                    out.null();
            }},
        dto_field{"assetId", &prefab_placement::asset_id, false, omit_member::absent},
        dto_field{"displayName", &prefab_placement::display_name, false, omit_member::absent},
    };
};

template <> struct dto<prefab_frame> {
    static constexpr auto fields = std::tuple{
        dto_field{"cellUnitMetres", &prefab_frame::cell_unit},
        dto_field{"heightUnitMetres", &prefab_frame::height_unit},
        dto_field{"rowDirection", &prefab_frame::row_direction, true, omit_member::never, &row_direction_name},
        dto_field{"datum", &prefab_frame::datum, true, omit_member::never, &height_datum},
    };
};

template <> struct dto<prefab_indoor_span> {
    static constexpr auto fields = std::tuple{
        dto_field{"id", &prefab_indoor_span::id},
        dto_field{"parentSpace", &prefab_indoor_span::parent_space},
        dto_field{"lowerOffsetUnits", &prefab_indoor_span::lower_offset_units},
        dto_field{"upperOffsetUnits", &prefab_indoor_span::upper_offset_units},
        dto_field{"domainTags", &prefab_indoor_span::domain_tags},
    };
};

template <> struct dto<prefab_surface> {
    static constexpr auto fields = std::tuple{
        dto_field{"id", &prefab_surface::id},
        dto_field{"frame", &prefab_surface::frame},
        dto_field{"role", &prefab_surface::role, true, omit_member::never, &surface_role},
        dto_field{"presencePolicy", &prefab_surface::presence_policy, true, omit_member::never, &presence_policy},
        dto_field{"paintTargetSurfaceId", &prefab_surface::paint_target_surface_id},
        dto_field{"indoorSpan", &prefab_surface::indoor_span},
        dto_field{"semanticSha256", &prefab_surface::semantic_sha256},
        dto_field{"paintPriority", &prefab_surface::paint_priority, false, omit_member::default_value, nullptr, nullptr,
                  true},
    };
};

} // namespace khaoz::worlddata::map::prefab_wire
