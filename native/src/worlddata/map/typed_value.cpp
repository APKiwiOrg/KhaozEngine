#include "typed_value.hpp"

#include "member_name.hpp"
#include "root_table.hpp"

#include "../json/json_reader.hpp"

#include <charconv>
#include <limits>

namespace khaoz::worlddata::map {
namespace {

template <typename Whole> void check_whole(const json_value& from, std::string_view path) {
    const auto read = from.kind() == json_kind::number ? whole_of(from) : std::nullopt;
    if (!read || *read < std::numeric_limits<Whole>::min() || *read > std::numeric_limits<Whole>::max())
        refuse_value(path);
}

void check_text(const json_value& from, std::string_view path) {
    if (from.kind() == json_kind::null)
        return;
    if (from.kind() != json_kind::string)
        refuse_value(path);
    (void)readable_text(from.string());
}

void check_list(std::size_t element, const json_value& from, value_reading& reading) {
    if (from.kind() == json_kind::null)
        return;
    if (from.kind() != json_kind::array)
        refuse_value(reading.path);
    from.for_each_element([&](std::size_t index, const json_value& value) {
        const path_step step(reading, index);
        check_value(element, value, reading);
    });
}

} // namespace

path_step::path_step(value_reading& reading, std::string_view member) : path_(reading.path), length_(path_.size()) {
    path_.push_back('.');
    path_.append(member);
}

path_step::path_step(value_reading& reading, std::size_t index) : path_(reading.path), length_(path_.size()) {
    path_.push_back('[');
    path_.append(std::to_string(index));
    path_.push_back(']');
}

void refuse_value(std::string_view path) {
    surface_detail::reject_surface(refusal(refusal_reason::schema_malformed).field_path(path));
}

void refuse_unreadable() { surface_detail::reject_surface(refusal(refusal_reason::schema_malformed)); }

std::string readable_text(const raw_text& text) {
    auto decoded = text.decoded();
    if (!decoded)
        refuse_unreadable();
    return *std::move(decoded);
}

float binary32_of(const value_reading& reading, const json_value& value) {
    float number = 0;
    (void)json::parse_number(reading.document_fp, value.number(), number);
    return number;
}

std::optional<std::int64_t> whole_of(const json_value& value) noexcept {
    const auto text = value.number();
    std::int64_t number = 0;
    const auto result = std::from_chars(text.data(), text.data() + text.size(), number);
    if (result.ec != std::errc{} || result.ptr != text.data() + text.size())
        return std::nullopt;
    return number;
}

std::optional<json_value> member_named(const json_value& from, std::string_view name) {
    std::optional<json_value> found;
    from.for_each_member([&](const raw_text& raw, const json_value& value) {
        if (same_member_name(readable_text(raw), name))
            found = value;
    });
    return found;
}

void check_value(std::size_t value, const json_value& from, value_reading& reading) {
    const auto [form, reference] = value_at(value);
    switch (form) {
    case value_form::binary32:
    case value_form::binary64:
        if (from.kind() != json_kind::number)
            refuse_value(reading.path);
        return;
    case value_form::int32:
        return check_whole<std::int32_t>(from, reading.path);
    case value_form::int64:
        return check_whole<std::int64_t>(from, reading.path);
    case value_form::boolean:
        if (from.kind() != json_kind::boolean || !from.boolean())
            refuse_value(reading.path);
        return;
    case value_form::text:
        return check_text(from, reading.path);
    case value_form::numeric_id:
        return check_numeric_id(from, true);
    case value_form::positive_numeric_id:
        return check_numeric_id(from, false);
    case value_form::optional:
        if (from.kind() != json_kind::null)
            check_value(reference, from, reading);
        return;
    case value_form::enumeration:
        if (!read_string_enum(from, enum_at(reference)))
            refuse_value(reading.path);
        return;
    case value_form::list:
        return check_list(reference, from, reading);
    case value_form::object:
        return check_object(reference, from, reading);
    case value_form::feature:
        return check_feature(from, reading);
    case value_form::shape:
        return check_shape(from, reading);
    case value_form::rational:
        return check_rational(from);
    case value_form::patch_key:
        return check_patch_key(from);
    case value_form::terrain_overrides:
        (void)check_terrain_overrides(from, reading);
        return;
    case value_form::surface_patches:
    case value_form::block:
        return;
    }
}

void check_object(std::size_t type, const json_value& from, value_reading& reading) {
    if (from.kind() == json_kind::null)
        return;
    if (from.kind() != json_kind::object)
        refuse_value(reading.path);
    const auto members = members_of(type);
    from.for_each_member([&](const raw_text& raw, const json_value& value) {
        const auto name = readable_text(raw);
        for (const auto& member : members) {
            if (!same_member_name(member.name, name))
                continue;
            const path_step step(reading, name);
            check_value(member.value, value, reading);
            return;
        }
    });
}

std::vector<std::optional<json_value>> table_members(std::size_t type, const json_value& from) {
    const auto members = members_of(type);
    std::vector<std::optional<json_value>> found(members.size());
    from.for_each_member([&](const raw_text& raw, const json_value& value) {
        const auto name = readable_text(raw);
        for (std::size_t i = 0; i < members.size(); ++i)
            if (same_member_name(members[i].name, name))
                found[i] = value;
    });
    return found;
}

void write_members(std::size_t type, const std::vector<std::optional<json_value>>& found, form_writer& out,
                   value_reading& reading, std::vector<form_writer::member>& members) {
    const auto table = members_of(type);
    for (std::size_t i = 0; i < table.size(); ++i) {
        const auto& member = table[i];
        const auto& value = found[i];
        if (!value) {
            if (!member.fallback.empty())
                members.push_back({member.name, [&out, &member] { out.copy(json_value::document(member.fallback)); }});
            continue;
        }
        if (member.omit != omission::never && value->kind() == json_kind::null &&
            value_at(member.value).form != value_form::numeric_id)
            continue;
        if (member.omit == omission::when_default && whole_of(*value) == 0)
            continue;
        members.push_back({member.name, [&out, &reading, &value = *value, index = member.value] {
                               write_value(index, value, out, reading);
                           }});
    }
}

void write_object(std::size_t type, const json_value& from, form_writer& out, value_reading& reading) {
    if (from.kind() == json_kind::null)
        return out.null();
    const auto found = table_members(type, from);
    std::vector<form_writer::member> members;
    write_members(type, found, out, reading, members);
    out.object(std::move(members));
}

void write_value(std::size_t value, const json_value& from, form_writer& out, value_reading& reading) {
    const auto [form, reference] = value_at(value);
    switch (form) {
    case value_form::binary32:
        return out.number(binary32_of(reading, from));
    case value_form::binary64: {
        double number = 0;
        (void)json::parse_number(reading.document_fp, from.number(), number);
        return out.number(number);
    }
    case value_form::int32:
    case value_form::int64:
        return out.integer(whole_of(from).value_or(0));
    case value_form::boolean:
        return out.boolean(from.boolean().value_or(false));
    case value_form::text:
        if (from.kind() == json_kind::null)
            return out.null();
        return out.text(readable_text(from.string()));
    case value_form::numeric_id:
    case value_form::positive_numeric_id:
        return write_numeric_id(from, out);
    case value_form::optional:
        if (from.kind() == json_kind::null)
            return out.null();
        return write_value(reference, from, out, reading);
    case value_form::enumeration: {
        const auto type = enum_at(reference);
        return write_string_enum(out, read_string_enum(from, type).value_or(0), type);
    }
    case value_form::list:
        if (from.kind() == json_kind::null)
            return out.null();
        return out.array([&] {
            from.for_each_element(
                [&](std::size_t, const json_value& element) { write_value(reference, element, out, reading); });
        });
    case value_form::object:
        return write_object(reference, from, out, reading);
    case value_form::feature:
        return write_feature(from, out, reading);
    case value_form::shape:
        return write_shape(from, out, reading);
    case value_form::rational:
        return write_rational(from, out);
    case value_form::patch_key:
        return write_patch_key(from, out);
    case value_form::terrain_overrides:
    case value_form::surface_patches:
    case value_form::block:
        return;
    }
}

} // namespace khaoz::worlddata::map
