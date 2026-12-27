#include "root_surfaces.hpp"

#include "normal_form.hpp"
#include "root_table.hpp"
#include "surface_page_json.hpp"
#include "typed_value.hpp"

#include <algorithm>
#include <numeric>
#include <span>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

std::optional<std::string> text_of(const std::optional<json_value>& value) {
    if (!value || value->kind() != json_kind::string)
        return std::nullopt;
    return readable_text(value->string());
}

std::int32_t int_of(const std::optional<json_value>& value) {
    if (!value || value->kind() != json_kind::number)
        return 0;
    return static_cast<std::int32_t>(whole_of(*value).value_or(0));
}

/// An enum member of the type table.
struct enum_place {
    std::string_view type;
    std::string_view member;
};

std::int64_t enum_of(const std::optional<json_value>& value, enum_place place) {
    if (!value)
        return 0;
    for (const auto& entry : members_of(type_named(place.type)))
        if (entry.name == place.member)
            return read_string_enum(*value, enum_at(value_at(entry.value).reference)).value_or(0);
    return 0;
}

std::optional<json_value> object_of(const std::optional<json_value>& value, std::string_view name) {
    if (!value || value->kind() != json_kind::object)
        return std::nullopt;
    return member_named(*value, name);
}

root_rational rational_of(const std::optional<json_value>& value) {
    return {int_of(object_of(value, "numerator")), int_of(object_of(value, "denominator"))};
}

std::optional<root_record_ref> record_of(const std::optional<json_value>& value) {
    if (!value || value->kind() != json_kind::object)
        return std::nullopt;
    root_record_ref record{text_of(member_named(*value, "id")), std::nullopt};
    if (const auto anchor = member_named(*value, "anchor"); anchor && anchor->kind() == json_kind::object) {
        const auto slot = [&](std::string_view name) {
            const auto text = text_of(member_named(*anchor, name));
            std::int64_t number = 0;
            if (text)
                (void)surface_detail::parse_integer(*text, number);
            return number;
        };
        record.anchor =
            surface_page_key{text_of(member_named(*anchor, "surfaceId")).value_or(""), slot("slotX"), slot("slotZ")};
    }
    return record;
}

std::optional<root_indoor_span> span_of(const std::optional<json_value>& value) {
    if (!value || value->kind() != json_kind::object)
        return std::nullopt;
    root_indoor_span span;
    span.id = text_of(member_named(*value, "id"));
    span.parent_space = record_of(member_named(*value, "parentSpace"));
    span.lower_offset_units = int_of(member_named(*value, "lowerOffsetUnits"));
    span.upper_offset_units = int_of(member_named(*value, "upperOffsetUnits"));
    if (const auto tags = member_named(*value, "domainTags"); tags && tags->kind() == json_kind::array)
        tags->for_each_element([&](std::size_t, const json_value& tag) { span.domain_tags.push_back(text_of(tag)); });
    return span;
}

root_surface surface_of(const json_value& value) {
    root_surface surface;
    surface.id = text_of(member_named(value, "id"));
    if (const auto frame = member_named(value, "frame"); frame && frame->kind() == json_kind::object)
        surface.frame = root_frame{
            rational_of(member_named(*frame, "cellUnitMetres")),
            rational_of(member_named(*frame, "heightUnitMetres")),
            enum_of(member_named(*frame, "rowDirection"), {"MapLatticeFrame", "rowDirection"}),
            enum_of(member_named(*frame, "datum"), {"MapLatticeFrame", "datum"}),
        };
    surface.role = enum_of(member_named(value, "role"), {"MapSurfaceRef", "role"});
    surface.presence_policy = enum_of(member_named(value, "presencePolicy"), {"MapSurfaceRef", "presencePolicy"});
    surface.paint_target_surface_id = text_of(member_named(value, "paintTargetSurfaceId"));
    surface.indoor_span = span_of(member_named(value, "indoorSpan"));
    surface.semantic_sha256 = text_of(member_named(value, "semanticSha256"));
    surface.paint_priority = int_of(member_named(value, "paintPriority"));
    return surface;
}

// The conditions on which MapSurfaceSemantics.SurfaceDigest returns a value.
bool digestible(const root_surface& surface) {
    constexpr std::int64_t paint_override = 2;
    const auto unit = [](root_rational value) { return value.numerator > 0 && value.denominator > 0; };
    if (!surface.id || surface_detail::whitespace(*surface.id) || !surface.frame)
        return false;
    if (surface.role < 0 || surface.role > paint_override || surface.presence_policy < 0 || surface.presence_policy > 1)
        return false;
    if (surface.role != paint_override && surface.paint_priority != 0)
        return false;
    const auto& frame = *surface.frame;
    if (!unit(frame.cell_unit) || !unit(frame.height_unit) || frame.row_direction < 0 || frame.row_direction > 1 ||
        frame.datum != 0)
        return false;
    return !surface.indoor_span || surface.indoor_span->parent_space;
}

} // namespace

std::vector<surface_row> read_surfaces(const std::optional<json_value>& surfaces) {
    std::vector<surface_row> rows;
    if (!surfaces || surfaces->kind() != json_kind::array)
        return rows;
    surfaces->for_each_element([&](std::size_t, const json_value& element) {
        if (element.kind() == json_kind::object)
            rows.push_back({element, surface_of(element)});
        else
            rows.push_back({});
    });
    return rows;
}

std::string hex_text(const digest256& digest) {
    constexpr std::string_view hex = "0123456789abcdef";
    std::string text;
    for (const auto byte : digest) {
        text.push_back(hex[std::to_integer<unsigned>(byte) >> 4U]);
        text.push_back(hex[std::to_integer<unsigned>(byte) & 0xfU]);
    }
    return text;
}

sha256_stream digest_stream(std::string_view prefix) {
    sha256_stream hash;
    hash.append(std::as_bytes(std::span(prefix)));
    return hash;
}

std::optional<std::string> surface_digest(const root_surface& surface, std::vector<patch_digest> patches,
                                          const fp::FpScope& document_fp) {
    if (!digestible(surface) || !surface.id || !surface.frame)
        return std::nullopt;
    // MapPatchKey orders by slot Z before slot X.
    std::ranges::sort(patches, {},
                      [](const patch_digest& patch) { return std::pair(patch.key.slot_z, patch.key.slot_x); });
    auto hash = digest_stream({"kemap/surface/1\0", 16});
    std::string body;
    form_writer out(document_fp, body, member_order::written, hash);
    const auto unit = [&](root_rational value) {
        out.object({{"numerator", [&, value] { out.integer(value.numerator); }},
                    {"denominator", [&, value] { out.integer(value.denominator); }}});
    };
    const auto text = [&](const std::optional<std::string>& value) { value ? out.text(*value) : out.null(); };
    const auto& frame = *surface.frame;
    std::vector<form_writer::member> members{
        {"id", [&] { out.text(*surface.id); }},
        {"frame",
         [&] {
             out.object({{"cellUnitMetres", [&] { unit(frame.cell_unit); }},
                         {"heightUnitMetres", [&] { unit(frame.height_unit); }},
                         {"rowDirection", [&] { out.integer(frame.row_direction); }},
                         {"datum", [&] { out.integer(frame.datum); }}});
         }},
        {"role", [&] { out.integer(surface.role); }},
        {"presencePolicy", [&] { out.integer(surface.presence_policy); }},
        {"paintTargetSurfaceId", [&] { text(surface.paint_target_surface_id); }},
    };
    if (surface.paint_priority != 0)
        members.push_back({"paintPriority", [&] { out.integer(surface.paint_priority); }});
    members.push_back({"indoorSpan", [&] {
                           if (!surface.indoor_span)
                               return out.null();
                           const auto& span = *surface.indoor_span;
                           const auto& parent = *span.parent_space;
                           const auto anchor = parent.anchor.value_or(surface_page_key{});
                           auto tags = span.domain_tags;
                           // A null tag sorts first, as StringComparer.Ordinal does.
                           std::ranges::stable_sort(tags, [](const auto& left, const auto& right) {
                               return right && (!left || surface_detail::ordinal_less{}(*left, *right));
                           });
                           out.object({
                               {"id", [&] { text(span.id); }},
                               {"parentSpace",
                                [&] {
                                    out.object({{"id", [&] { text(parent.id); }},
                                                {"anchor", [&] {
                                                     out.object(
                                                         {{"surfaceId", [&] { out.text(anchor.surface_id); }},
                                                          {"slotX", [&] { out.text(std::to_string(anchor.slot_x)); }},
                                                          {"slotZ", [&] { out.text(std::to_string(anchor.slot_z)); }}});
                                                 }}});
                                }},
                               {"lowerOffsetUnits", [&] { out.integer(span.lower_offset_units); }},
                               {"upperOffsetUnits", [&] { out.integer(span.upper_offset_units); }},
                               {"domainTags",
                                [&] {
                                    out.array([&] {
                                        for (const auto& tag : tags)
                                            text(tag);
                                    });
                                }},
                           });
                       }});
    members.push_back(
        {"patches", [&] {
             out.array([&] {
                 for (const auto& patch : patches)
                     out.object({{"key",
                                  [&] {
                                      out.object({{"surfaceId", [&] { out.text(patch.key.surface_id); }},
                                                  {"slotX", [&] { out.text(std::to_string(patch.key.slot_x)); }},
                                                  {"slotZ", [&] { out.text(std::to_string(patch.key.slot_z)); }}});
                                  }},
                                 {"semanticSha256", [&] { out.text(hex_text(patch.sha256)); }}});
             });
         }});
    out.object(std::move(members));
    out.flush();
    return hex_text(hash.digest());
}

} // namespace khaoz::worlddata::map
