#pragma once

#include "building_records.hpp"
#include "prefab_dto.hpp"
#include "resource_transforms.hpp"

namespace khaoz::worlddata::map::prefab_wire {

template <> struct converter<prefab_vector> {
    static prefab_vector read(dto_reading& reading, const json_value& value, std::string_view path);
    static void write(form_writer& out, const prefab_vector& value);
};

template <> struct converter<prefab_marker_binding> {
    static prefab_marker_binding read(dto_reading& reading, const json_value& value, std::string_view path);
    static void write(form_writer& out, const prefab_marker_binding& value);
};

[[nodiscard]] std::string_view reference_scope(const json_value& value, std::string_view path);
[[nodiscard]] std::string_view shadow_kind(const json_value& value, std::string_view path);
[[nodiscard]] std::string_view height_mode(const json_value& value, std::string_view path);

inline constexpr auto reference_order = [](const prefab_reference& row) {
    return std::array{row.scope, row.kind, row.id};
};

template <> struct dto<prefab_reference> {
    static constexpr auto fields = std::tuple{
        dto_field{"scope", &prefab_reference::scope, true, omit_member::never, &reference_scope},
        dto_field{"kind", &prefab_reference::kind, true, omit_member::never, &child_kind},
        dto_field{"id", &prefab_reference::id},
    };
};

template <> struct dto<prefab_roof_link> {
    static constexpr auto fields = std::tuple{
        dto_field{"id", &prefab_roof_link::id},
        dto_field{"roof", &prefab_roof_link::roof},
        dto_field{"rooms", &prefab_roof_link::rooms, true, omit_member::never, nullptr,
                  &write_dto_sorted<prefab_reference, reference_order>},
        dto_field{"groups", &prefab_roof_link::groups, true, omit_member::never, nullptr,
                  &write_dto_sorted<prefab_reference, reference_order>},
        dto_field{"aboveY", &prefab_roof_link::above_y},
    };
};

template <> struct dto<prefab_roof_group> {
    static constexpr auto fields = std::tuple{
        dto_field{"id", &prefab_roof_group::id},
        dto_field{"rooms", &prefab_roof_group::rooms, true, omit_member::never, nullptr,
                  &write_dto_sorted<prefab_reference, reference_order>},
    };
};

template <> struct dto<prefab_shadow_exclusion> {
    static constexpr auto fields = std::tuple{
        dto_field{"kind", &prefab_shadow_exclusion::kind, true, omit_member::never, &shadow_kind},
        dto_field{"radius", &prefab_shadow_exclusion::radius, false, omit_member::absent, nullptr, nullptr, true},
        dto_field{"min", &prefab_shadow_exclusion::min, false, omit_member::absent, nullptr, nullptr, true},
        dto_field{"max", &prefab_shadow_exclusion::max, false, omit_member::absent, nullptr, nullptr, true},
        dto_field{"margin", &prefab_shadow_exclusion::margin, false, omit_member::absent, nullptr, nullptr, true},
    };
};

template <> struct dto<prefab_light> {
    static constexpr auto fields = std::tuple{
        dto_field{"payloadVersion", &prefab_light::payload_version},
        dto_field{"id", &prefab_light::id},
        dto_field{"owner", &prefab_light::owner},
        dto_field{"position", &prefab_light::position},
        dto_field{"colour", &prefab_light::colour},
        dto_field{"intensity", &prefab_light::intensity},
        dto_field{"radius", &prefab_light::radius},
        dto_field{"castShadows", &prefab_light::cast_shadows},
        dto_field{"shadowExclusion", &prefab_light::shadow_exclusion, false, omit_member::absent, nullptr, nullptr,
                  true},
    };
};

template <> struct dto<prefab_marker> {
    static constexpr auto fields = std::tuple{
        dto_field{"payloadVersion", &prefab_marker::payload_version},
        dto_field{"id", &prefab_marker::id},
        dto_field{"name", &prefab_marker::name},
        dto_field{"position", &prefab_marker::position},
        dto_field{"yawRadians", &prefab_marker::yaw_radians},
        dto_field{"role", &prefab_marker::role},
        dto_field{"enabled", &prefab_marker::enabled},
        dto_field{"tags", &prefab_marker::tags},
        dto_field{"heightMode", &prefab_marker::height_mode, false, omit_member::absent, &height_mode, nullptr, true},
        dto_field{"supportBinding", &prefab_marker::support_binding, false, omit_member::absent, nullptr, nullptr,
                  true},
        dto_field{"archetypeId", &prefab_marker::archetype_id, false, omit_member::absent, nullptr, nullptr, true},
    };
};

template <> struct dto<prefab_storey> {
    static constexpr auto fields = std::tuple{
        dto_field{"payloadVersion", &prefab_storey::payload_version},
        dto_field{"id", &prefab_storey::id},
        dto_field{"name", &prefab_storey::name},
        dto_field{"instanceId", &prefab_storey::instance_id},
    };
};

} // namespace khaoz::worlddata::map::prefab_wire
