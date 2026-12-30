#include "effective_annotation_digest.hpp"

#include "building_codec.hpp"
#include "prefab_value_codec.hpp"
#include "root_surfaces.hpp"

#include "common/fp_scope.hpp"

#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

template <typename Rows> void rows(form_writer& output, const Rows& values) {
    output.array([&] {
        for (const auto& value : values)
            prefab_wire::write_dto(output, value);
    });
}

void roof_group(form_writer& output, const roof_group_view& value) {
    output.object({{"id", [&] { output.text(value.id); }}, {"rooms", [&] { rows(output, value.rooms); }}});
}

void roof_link(form_writer& output, const roof_link_view& value) {
    output.object({{"id", [&] { output.text(value.id); }},
                   {"roof", [&] { prefab_wire::write_dto(output, value.roof); }},
                   {"rooms", [&] { rows(output, value.rooms); }},
                   {"groups", [&] { rows(output, value.groups); }},
                   {"aboveY", [&] { output.number(value.above_y); }}});
}

void exact(form_writer& output, exact_value value) {
    output.object({{"numerator", [&] { output.integer(value.numerator()); }},
                   {"denominator", [&] { output.integer(value.denominator()); }},
                   {"sign", [&] { output.integer(value.sign()); }}});
}

void point(form_writer& output, exact_point value) {
    output.object({{"x", [&] { exact(output, value.x); }},
                   {"y", [&] { exact(output, value.y); }},
                   {"z", [&] { exact(output, value.z); }}});
}

void optional_text(form_writer& output, std::optional<std::string_view> value) {
    if (value)
        output.text(*value);
    else
        output.null();
}

void optional_number(form_writer& output, std::optional<float> value) {
    if (value)
        output.number(*value);
    else
        output.null();
}

void light(form_writer& output, const effective_annotation_light& resolved) {
    const auto& row = resolved.value;
    std::vector<form_writer::member> members{
        {"payloadVersion", [&] { output.integer(row.payload_version); }},
        {"id", [&] { output.text(row.id); }},
        {"ownerPlacementId", [&] { optional_text(output, row.owner ? std::optional(row.owner->id) : std::nullopt); }},
        {"position", [&] { point(output, resolved.point); }},
        {"colour", [&] { prefab_wire::converter<prefab_vector>::write(output, row.colour); }},
        {"intensity", [&] { output.number(row.intensity); }},
        {"radius", [&] { output.number(row.radius); }},
        {"castShadows", [&] { output.boolean(row.cast_shadows); }},
    };
    if (row.shadow_exclusion)
        members.emplace_back("shadowExclusion", [&] { prefab_wire::write_dto(output, *row.shadow_exclusion); });
    output.object(std::move(members));
}

void binding(form_writer& output, const prefab_placement_binding& value) {
    output.object({{"kind", [&] { output.text(value.kind); }},
                   {"surfaceId", [&] { optional_text(output, value.surface_id); }},
                   {"spaceId", [&] { optional_text(output, value.space_id); }},
                   {"referenceY", [&] { optional_number(output, value.reference_y); }},
                   {"searchBelow", [&] { optional_number(output, value.search_below); }},
                   {"searchAbove", [&] { optional_number(output, value.search_above); }}});
}

void face(form_writer& output, const support_face_key& value) {
    output.object({{"ownerId", [&] { output.text(value.owner); }},
                   {"patch", [&] { prefab_wire::converter<patch_key_view>::write(output, value.patch); }},
                   {"primitive", [&] { output.integer(value.cell); }},
                   {"parentTriangle", [&] { output.integer(value.parent); }},
                   {"child", [&] { output.integer(value.child); }},
                   {"side", [&] { output.text(value.side == boundary_side::front ? "Front" : "Back"); }}});
}

void height(form_writer& output, const effective_marker_height& value) {
    std::vector<form_writer::member> members{{"mode", [&] { output.text(value.mode); }}};
    if (value.binding)
        members.emplace_back("binding", [&] { binding(output, *value.binding); });
    if (value.face)
        members.emplace_back("face", [&] { face(output, *value.face); });
    if (value.space)
        members.emplace_back("spaceId", [&] { output.text(*value.space); });
    if (value.via)
        members.emplace_back("via", [&] {
            output.object(
                {{"id", [&] { output.text(value.via->id); }},
                 {"anchor", [&] { prefab_wire::converter<patch_key_view>::write(output, value.via->anchor); }}});
        });
    if (value.world_y)
        members.emplace_back("worldY", [&] { output.number(*value.world_y); });
    output.object(std::move(members));
}

void marker(form_writer& output, const effective_marker& resolved) {
    const auto& row = *resolved.value;
    std::vector<form_writer::member> members{
        {"payloadVersion", [&] { output.integer(row.payload_version); }},
        {"id", [&] { output.text(row.id); }},
        {"name", [&] { output.text(row.name); }},
        {"position", [&] { point(output, resolved.point); }},
        {"yawRadians", [&] { output.number(resolved.yaw); }},
        {"role", [&] { output.text(row.role); }},
        {"enabled", [&] { output.boolean(row.enabled); }},
        {"tags",
         [&] {
             output.array([&] {
                 for (const auto tag : row.tags)
                     output.text(tag);
             });
         }},
        {"instanceId", [&] { optional_text(output, resolved.instance); }},
    };
    if (resolved.height)
        members.emplace_back("heightProvenance", [&] { height(output, *resolved.height); });
    if (row.archetype_id)
        members.emplace_back("archetypeId", [&] { output.text(*row.archetype_id); });
    output.object(std::move(members));
}

} // namespace

std::variant<std::string, refusal> effective_annotations_digest(roof_intent_view roofs,
                                                                std::span<const effective_annotation_light> lights,
                                                                std::span<const effective_marker> markers) noexcept {
    try {
        if (roofs.roofs.empty() && roofs.links.empty() && roofs.groups.empty() && lights.empty() && markers.empty())
            return std::string{};
        const auto version_two =
            std::ranges::any_of(markers, [](const auto& row) { return row.value->payload_version == 2; });
        const std::string_view domain = version_two ? std::string_view("kemap/effective-annotations/2\0", 30)
                                                    : std::string_view("kemap/effective-annotations/1\0", 30);
        auto hash = digest_stream(domain);
        const fp::FpScope scope;
        std::string buffer;
        form_writer output(scope, buffer, member_order::written, hash);
        std::vector<form_writer::member> members;
        if (!roofs.roofs.empty())
            members.emplace_back("roofs", [&] { rows(output, roofs.roofs); });
        members.emplace_back("links", [&] {
            output.array([&] {
                for (const auto& row : roofs.links)
                    roof_link(output, row);
            });
        });
        members.emplace_back("groups", [&] {
            output.array([&] {
                for (const auto& row : roofs.groups)
                    roof_group(output, row);
            });
        });
        members.emplace_back("lights", [&] {
            output.array([&] {
                for (const auto& row : lights)
                    light(output, row);
            });
        });
        members.emplace_back("markers", [&] {
            output.array([&] {
                for (const auto& row : markers)
                    marker(output, row);
            });
        });
        output.object(std::move(members));
        if (!output.finite())
            return refusal(refusal_reason::value_nonfinite);
        output.flush();
        return hex_text(hash.digest());
    } catch (const std::bad_alloc&) {
        return refusal(refusal_reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(refusal_reason::out_of_memory);
    }
}

} // namespace khaoz::worlddata::map
