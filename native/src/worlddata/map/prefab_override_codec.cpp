#include "prefab_child_codec.hpp"

#include <array>
#include <cstdint>
#include <type_traits>

namespace khaoz::worlddata::map::prefab_wire {
namespace {

constexpr std::array<std::string_view, 7> override_fields{"type",      "child",   "previous", "value",
                                                          "transform", "assetId", "tags"};

enum class override_kind : std::uint8_t { remove, replace, add, transform, placement, unknown };
constexpr std::array<std::string_view, 5> types{"Remove", "Replace", "Add", "Transform", "Placement"};

override_kind kind_of(std::string_view type) {
    return static_cast<override_kind>(std::ranges::find(types, type) - types.begin());
}

template <typename T>
std::optional<T> read_optional(dto_reading& reading, const object_fields<override_fields.size()>& fields,
                               std::size_t field) {
    if (fields.has(field))
        return read_dto<std::optional<T>>(reading, fields[field], "$");
    return std::nullopt;
}

std::optional<std::vector<std::string_view>> read_tags(dto_reading& reading, const json_value& value) {
    if (value.kind() == json_kind::null)
        return std::nullopt;
    return list(value, "$", [&](const json_value& tag, std::string_view path) {
        if (tag.kind() == json_kind::null)
            reject(refusal(refusal_reason::schema_value_required).field_path(path));
        return text(reading.strings, tag, path);
    });
}

prefab_override_value read_payload(dto_reading& reading, const object_fields<override_fields.size()>& fields,
                                   override_kind kind, std::string_view type, const prefab_child_key& child) {
    switch (kind) {
    case override_kind::remove:
        if (fields.has(2) && fields[2].kind() != json_kind::null)
            return prefab_remove_override{
                std::make_unique<const prefab_override>(read_dto<prefab_override>(reading, fields[2], "$"))};
        return prefab_remove_override{};
    case override_kind::replace:
        return prefab_replace_override{
            std::make_unique<const prefab_child>(read_dto<prefab_child>(reading, fields[3], "$"))};
    case override_kind::add:
        return prefab_add_override{
            std::make_unique<const prefab_child>(read_dto<prefab_child>(reading, fields[3], "$"))};
    case override_kind::transform:
        return read_dto<prefab_transform>(reading, fields[4], "$");
    case override_kind::placement:
        return prefab_placement_override{read_optional<prefab_transform>(reading, fields, 4),
                                         read_optional<std::string_view>(reading, fields, 5),
                                         fields.has(6) ? read_tags(reading, fields[6]) : std::nullopt};
    case override_kind::unknown:
        refuse_operation(type, child);
    }
    refuse_unreadable();
}

} // namespace

void converter<prefab_override>::require(const json_value& value, std::string_view path) {
    const auto type = submitted_type(value, path);
    if (!type)
        return;
    const auto kind = kind_of(*type);
    const object_fields fields(value, override_fields);
    fields.require(1, path);
    if (kind == override_kind::replace || kind == override_kind::add)
        fields.require(3, path);
    if (kind == override_kind::transform)
        fields.require(4, path);
    require_dto<prefab_child_key>(fields[1], member_path(path, "child"));
    if ((kind == override_kind::replace || kind == override_kind::add) && fields.has(3))
        converter<prefab_child>::require(fields[3], member_path(path, "value"));
    if (kind == override_kind::remove && fields.has(2))
        converter<prefab_override>::require(fields[2], member_path(path, "previous"));
    if ((kind == override_kind::transform || kind == override_kind::placement) && fields.has(4))
        require_dto<prefab_transform>(fields[4], member_path(path, "transform"));
}

prefab_override converter<prefab_override>::read(dto_reading& reading, const json_value& value, std::string_view path) {
    const auto type = submitted_type(value, "$");
    if (!type)
        refuse_value(path);
    const auto kind = kind_of(*type);
    const auto all = std::span(override_fields);
    constexpr std::array<std::string_view, 3> with_value{"type", "child", "value"};
    constexpr std::array<std::string_view, 3> with_transform{"type", "child", "transform"};
    if (kind == override_kind::replace || kind == override_kind::add)
        check_custom_members(value, with_value, {}, "$");
    else if (kind == override_kind::transform)
        check_custom_members(value, with_transform, {}, "$");
    else if (kind == override_kind::remove)
        check_custom_members(value, all.first(2), all.subspan(2, 1), "$");
    else
        check_custom_members(value, all.first(2),
                             kind == override_kind::placement ? std::span<const std::string_view>(all.last(3))
                                                              : std::span<const std::string_view>{},
                             "$");
    const object_fields fields(value, override_fields);
    const auto child = read_dto<prefab_child_key>(reading, fields[1], "$");
    return {child, read_payload(reading, fields, kind, *type, child)};
}

void converter<prefab_override>::write(form_writer& out, const prefab_override& row) {
    std::vector<form_writer::member> members{{"type", [&] { out.text(types[row.value.index()]); }},
                                             {"child", [&] { write_dto(out, row.child); }}};
    std::visit(
        [&]<typename T>(const T& value) {
            if constexpr (std::is_same_v<T, prefab_remove_override>) {
                if (value.previous)
                    members.push_back({"previous", [&out, &value] { write_dto(out, *value.previous); }});
            } else if constexpr (std::is_same_v<T, prefab_replace_override> || std::is_same_v<T, prefab_add_override>) {
                members.push_back({"value", [&out, &value] { write_dto(out, *value.value); }});
            } else if constexpr (std::is_same_v<T, prefab_transform>) {
                members.push_back({"transform", [&out, &value] { write_dto(out, value); }});
            } else {
                if (value.transform)
                    members.push_back({"transform", [&out, &value] { write_dto(out, *value.transform); }});
                if (value.asset_id)
                    members.push_back({"assetId", [&out, &value] { out.text(*value.asset_id); }});
                if (value.tags)
                    members.push_back({"tags", [&out, &value] { write_dto(out, *value.tags); }});
            }
        },
        row.value);
    out.object(std::move(members));
}

} // namespace khaoz::worlddata::map::prefab_wire
