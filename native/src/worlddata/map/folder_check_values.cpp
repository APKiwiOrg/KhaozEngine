#include "folder_check_values.hpp"

#include "map_root.hpp"
#include "member_name.hpp"
#include "refusal_error.hpp"
#include "root_table.hpp"
#include "typed_value.hpp"

#include "../json/json_reader.hpp"

#include <algorithm>
#include <optional>

namespace khaoz::worlddata::map::check {
namespace {

const table_member& root_member(std::string_view name) {
    const auto members = members_of(type_named("MapDocument"));
    const auto found = std::ranges::find(members, name, &table_member::name);
    if (found == members.end())
        reject(refusal(refusal_reason::schema_malformed).field_path(name));
    return *found;
}

/// A member that is null counts as one that is not there.
std::optional<json_value> given(const std::optional<json_value>& value) {
    return value && value->kind() == json_kind::null ? std::nullopt : value;
}
std::string text_in(const json_value& from, std::string_view name) {
    const auto found = given(member_named(from, name));
    return found ? readable_text(found->string()) : std::string();
}

/// The kind of a shape or a feature, which C# finds by the exact name of its member.
std::string kind_of_choice(const json_value& from) {
    std::string kind;
    from.for_each_member([&](const raw_text& name, const json_value& value) {
        if (readable_text(name) == "type" && value.kind() == json_kind::string)
            kind = readable_text(value.string());
    });
    return kind;
}

template <typename Number> Number number_of(const fp::FpScope& scope, const json_value& from) {
    Number number = 0;
    if (from.kind() != json_kind::number ||
        json::parse_number(scope, from.number(), number) != json::number_status::parsed)
        reject(refusal(refusal_reason::schema_malformed));
    return number;
}

} // namespace

template <typename Number> void json_values::add_number(fact_values& to, const json_value& from) const {
    to.add(number_of<Number>(scope_, from));
}

fact_values json_values::member(std::string_view name) const {
    const auto& member = root_member(name);
    fact_values values;
    if (const auto found = given(root_.member(name)))
        add_value(values, member.value, *found);
    else if (!member.fallback.empty())
        add_value(values, member.value, json_value::document(member.fallback));
    return values;
}

std::vector<json_values::list_row> json_values::rows(const row_list& list) const {
    std::vector<list_row> rows;
    const auto type = value_at(value_at(root_member(list.member).value).reference).reference;
    if (const auto found = given(root_.member(list.member)))
        found->for_each_element([&](std::size_t, const json_value& row) {
            auto& added = rows.emplace_back();
            added.name = text_in(row, list.name);
            add_members(added.values, type, row, list.left_out);
            added.had_left_out = !list.left_out.empty() && !text_in(row, list.left_out).empty();
        });
    return rows;
}

void json_values::add_value(fact_values& to, std::size_t value, const json_value& from) const {
    const auto [form, reference] = value_at(value);
    const bool there = from.kind() != json_kind::null;
    to.add(there);
    if (!there)
        return;
    switch (form) {
    case value_form::binary32:
        return add_number<float>(to, from);
    case value_form::binary64:
        return add_number<double>(to, from);
    case value_form::int32:
    case value_form::int64:
        to.add(whole_of(from));
        return;
    case value_form::boolean:
        to.add(from.boolean());
        return;
    case value_form::text:
    case value_form::numeric_id:
    case value_form::positive_numeric_id:
        to.add(readable_text(from.string()));
        return;
    case value_form::optional:
        return add_value(to, reference, from);
    case value_form::enumeration:
        to.add(read_string_enum(from, enum_at(reference)));
        return;
    case value_form::list: {
        std::size_t count = 0;
        from.for_each_element([&](std::size_t, const json_value& element) {
            add_value(to, reference, element);
            ++count;
        });
        to.add(count);
        return;
    }
    case value_form::object:
        return add_members(to, reference, from, {});
    case value_form::feature:
    case value_form::shape:
        return add_choice(to, form == value_form::shape, from);
    case value_form::rational: {
        const auto [numerator, denominator] = rational_of(from);
        to.add(numerator).add(denominator);
        return;
    }
    case value_form::patch_key:
        to.add(patch_key_of(from).view());
        return;
    case value_form::terrain_overrides:
    case value_form::surface_patches:
    case value_form::block:
        reject(refusal(refusal_reason::schema_malformed));
    }
}

void json_values::add_members(fact_values& to, std::size_t type, const json_value& from,
                              std::string_view left_out) const {
    const auto table = members_of(type);
    std::vector<std::optional<json_value>> found(table.size());
    from.for_each_member([&](const raw_text& raw, const json_value& value) {
        const auto name = readable_text(raw);
        const auto known =
            std::ranges::find_if(table, [&](const table_member& row) { return same_member_name(row.name, name); });
        if (known != table.end())
            found[static_cast<std::size_t>(known - table.begin())] = given(value);
        else if (converted_ && name != "type")
            to.add(name);
    });
    for (std::size_t at = 0; at < table.size(); ++at) {
        const auto& member = table[at];
        if (member.name == left_out)
            continue;
        auto value = found[at];
        if (!value && !member.fallback.empty())
            value = json_value::document(member.fallback);
        const bool there = value && (member.omit != omission::when_default || whole_of(*value) != 0);
        to.add(there);
        if (value && there)
            add_value(to, member.value, *value);
    }
}

void json_values::add_choice(fact_values& to, bool shape, const json_value& from) const {
    const auto choices = shape ? shape_choices() : engine_features();
    const auto kind = kind_of_choice(from);
    const auto found = std::ranges::find(choices, kind, &table_choice::name);
    if (found == choices.end())
        reject(refusal(refusal_reason::schema_malformed));
    to.add(kind);
    add_members(to, found->type, from, {});
}

void visit_areas(const fp::FpScope& scope, const map_root& root,
                 const std::function<void(std::string_view name, std::span<const area_corner> corners)>& visit) {
    const auto corners_of = [&](const json_value& shape) {
        std::vector<area_corner> corners;
        const auto number = [&](std::string_view member) {
            const auto value = given(member_named(shape, member));
            return value ? double{number_of<float>(scope, *value)} : 0.0;
        };
        const auto kind = kind_of_choice(shape);
        if (kind == "disc") {
            corners.push_back({number("centerX") - number("radius"), number("centerZ") - number("radius")});
        } else if (kind == "rect") {
            corners = {{number("minX"), number("minZ")}, {number("maxX"), number("maxZ")}};
        } else if (const auto points = given(member_named(shape, "points"))) {
            points->for_each_element([&](std::size_t, const json_value& point) {
                std::vector<double> at;
                point.for_each_element(
                    [&](std::size_t, const json_value& value) { at.push_back(number_of<float>(scope, value)); });
                if (at.size() == 2)
                    corners.push_back({at[0], at[1]});
            });
        }
        return corners;
    };
    if (const auto areas = given(root.member("regions")))
        areas->for_each_element([&](std::size_t, const json_value& area) {
            const auto shape = given(member_named(area, "shape"));
            const auto corners = shape ? corners_of(*shape) : std::vector<area_corner>();
            if (corners.empty())
                reject(refusal(refusal_reason::schema_malformed).field_path("regions"));
            visit(text_in(area, "name"), corners);
        });
}

} // namespace khaoz::worlddata::map::check
