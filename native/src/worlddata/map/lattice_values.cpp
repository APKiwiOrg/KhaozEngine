#include "typed_value.hpp"

#include "member_name.hpp"
#include "surface_pages.hpp"

#include <charconv>
#include <limits>
#include <numeric>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

std::string member_path(std::string_view name) { return std::string("$.") + std::string(name); }

struct rational {
    std::int32_t numerator;
    std::int32_t denominator;
};

rational read_rational(const json_value& from) {
    if (from.kind() != json_kind::object)
        surface_detail::reject_surface(refusal(reason::schema_object_required).field_path("$"));
    std::optional<std::int32_t> numerator;
    std::optional<std::int32_t> denominator;
    from.for_each_member([&](const raw_text& raw, const json_value& value) {
        const auto name = readable_text(raw);
        const auto refuse = [&](reason code) {
            surface_detail::reject_surface(refusal(code).field_path(std::string_view(member_path(name))));
        };
        const auto part = value.kind() == json_kind::number ? whole_of(value) : std::nullopt;
        if (!part || *part < std::numeric_limits<std::int32_t>::min() ||
            *part > std::numeric_limits<std::int32_t>::max())
            refuse(reason::schema_value_required);
        auto* const slot = same_member_name(name, "numerator")     ? &numerator
                           : same_member_name(name, "denominator") ? &denominator
                                                                   : nullptr;
        if (slot == nullptr)
            refuse(reason::schema_member_unknown);
        if (slot->has_value())
            refuse(reason::schema_member_duplicate);
        *slot = static_cast<std::int32_t>(*part);
    });
    if (!numerator || !denominator)
        surface_detail::reject_surface(
            refusal(reason::schema_member_missing).field_path(!numerator ? "$.numerator" : "$.denominator"));
    // MapRational refuses through a document error, which keeps its own field path or none.
    if (*numerator <= 0 || *denominator <= 0)
        surface_detail::reject_surface(refusal(reason::value_outside_range)
                                           .field_path(*numerator <= 0 ? "numerator" : "denominator")
                                           .actual_integer(*numerator <= 0 ? *numerator : *denominator)
                                           .minimum_integer(1));
    if (std::gcd(*numerator, *denominator) != 1)
        surface_detail::reject_surface(
            refusal(reason::surface_unit_unreduced).numerator(*numerator).denominator(*denominator));
    return {*numerator, *denominator};
}

struct patch_key {
    std::string surface_id;
    std::int64_t slot_x;
    std::int64_t slot_z;
};

patch_key read_patch_key(const json_value& from) {
    if (from.kind() != json_kind::object)
        surface_detail::reject_surface(refusal(reason::schema_object_required).field_path("$"));
    std::optional<std::string> surface;
    std::optional<std::int64_t> x;
    std::optional<std::int64_t> z;
    const auto keyed = [&](reason code, std::string_view path) {
        auto refused = refusal(code).field_path(path);
        if (surface)
            refused.surface_id(std::string_view(*surface));
        return refused;
    };
    const auto read_slot = [&](const json_value& value, const std::string& path) {
        if (value.kind() != json_kind::string)
            surface_detail::reject_surface(keyed(reason::schema_value_required, path));
        const auto text = readable_text(value.string());
        std::int64_t slot = 0;
        const auto* const first = text.data() + (text.starts_with('+') ? 1 : 0);
        const auto result = std::from_chars(first, text.data() + text.size(), slot);
        if (result.ec != std::errc{} || result.ptr != text.data() + text.size() || text != std::to_string(slot))
            surface_detail::reject_surface(
                keyed(reason::schema_int64_malformed, path).actual_text(std::string_view(text)));
        return slot;
    };
    from.for_each_member([&](const raw_text& raw, const json_value& value) {
        const auto name = readable_text(raw);
        const auto path = member_path(name);
        if (same_member_name(name, "surfaceId")) {
            if (surface || value.kind() != json_kind::string)
                surface_detail::reject_surface(
                    keyed(surface ? reason::schema_member_duplicate : reason::schema_value_required, path));
            surface = readable_text(value.string());
        } else if (same_member_name(name, "slotX") || same_member_name(name, "slotZ")) {
            auto& slot = same_member_name(name, "slotX") ? x : z;
            if (slot)
                surface_detail::reject_surface(keyed(reason::schema_member_duplicate, path));
            slot = read_slot(value, path);
        } else {
            surface_detail::reject_surface(keyed(reason::schema_member_unknown, path));
        }
    });
    const bool blank = !surface || surface_detail::whitespace(*surface);
    if (blank || !x || !z)
        surface_detail::reject_surface(keyed(reason::schema_value_required, blank ? "$.surfaceId"
                                                                            : !x  ? "$.slotX"
                                                                                  : "$.slotZ"));
    return {*std::move(surface), *x, *z};
}

} // namespace

void check_rational(const json_value& from) { (void)read_rational(from); }

void write_rational(const json_value& from, form_writer& out) {
    const auto unit = read_rational(from);
    out.object(
        {{"numerator", [&] { out.integer(unit.numerator); }}, {"denominator", [&] { out.integer(unit.denominator); }}});
}

void check_patch_key(const json_value& from) { (void)read_patch_key(from); }

void write_patch_key(const json_value& from, form_writer& out) {
    const auto key = read_patch_key(from);
    out.object({{"surfaceId", [&] { out.text(key.surface_id); }},
                {"slotX", [&] { out.text(std::to_string(key.slot_x)); }},
                {"slotZ", [&] { out.text(std::to_string(key.slot_z)); }}});
}

} // namespace khaoz::worlddata::map
