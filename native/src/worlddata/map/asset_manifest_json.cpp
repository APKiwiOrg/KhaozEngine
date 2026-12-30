#include "asset_manifest_json.hpp"

#include "map_text.hpp"
#include "string_enum.hpp"

#include <algorithm>
#include <cmath>
#include <set>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map::asset_wire {
namespace {

const auto resource_kind_values = []() noexcept {
    constexpr auto count = static_cast<std::size_t>(asset_resource_kind::prefab) + 1;
    std::array<enum_name, count> values{};
    for (std::size_t index = 0; index < values.size(); ++index)
        values[index] = {asset_kind_name(static_cast<asset_resource_kind>(index)), static_cast<std::int64_t>(index)};
    return values;
}();

void add_entry(asset_entry_budget& count) {
    if (const auto error = count.add(1))
        reject(*error);
}

} // namespace

void reject_duplicate_members(const json_value& root) {
    struct frame {
        explicit frame(const json_value& value) : children(value) {}
        json_children children;
        std::set<std::string, ordinal_less> names;
    };
    std::vector<frame> stack;
    const auto descend = [&](const json_value& value) {
        if (value.kind() == json_kind::object || value.kind() == json_kind::array)
            stack.emplace_back(value);
    };
    descend(root);
    while (!stack.empty()) {
        auto next = stack.back().children.next();
        if (!next) {
            stack.pop_back();
            continue;
        }
        if (next->name && !stack.back().names.insert(readable_text(*next->name)).second)
            refuse_unreadable();
        descend(next->value);
    }
}

refusal with_json_position(refusal detail, std::string_view text, std::size_t offset) noexcept {
    const auto prefix = clamped_substr(text, 0, offset);
    const auto last_line = prefix.find_last_of('\n');
    detail.line_number(std::ranges::count(prefix, '\n'));
    detail.byte_position_in_line(
        static_cast<std::int64_t>(last_line == std::string_view::npos ? prefix.size() : prefix.size() - last_line - 1));
    return detail;
}

std::size_t token_end(const json_value& value) {
    auto reader = value.tokens();
    reader.read();
    return reader.position();
}

std::size_t object_end(const json_value& value) {
    auto reader = value.tokens();
    const auto parent = reader.depth();
    do {
        reader.read();
    } while (reader.depth() > parent);
    return reader.position();
}

refusal manifest_shape::locate(refusal detail, std::size_t position) const noexcept {
    // JsonElement.Deserialize reports positions relative to the first token.
    const auto start = text_.find_first_not_of(" \t\r\n");
    const auto offset = std::min(position, start);
    return with_json_position(std::move(detail), std::string_view(text_.data() + offset, text_.size() - offset),
                              position - offset);
}

void manifest_shape::fail(std::string_view path, std::size_t position) const {
    reject(locate(refusal(reason::schema_malformed).field_path(path), position));
}

void manifest_shape::kind(const json_value& value, std::string_view path, json_kind expected) const {
    if (value.kind() != expected)
        fail(path, token_end(value));
}

void manifest_shape::text(const json_value& value, std::string_view path) const {
    if (value.kind() != json_kind::null) {
        kind(value, path, json_kind::string);
        if (value.string().fault != json::text_fault::none)
            fail(path, token_end(value));
    }
}

void manifest_shape::version(const json_value& value, std::string_view path) const {
    std::int32_t parsed{};
    if (value.kind() != json_kind::number || !parse_integer(value.number(), parsed))
        fail(path, token_end(value));
}

void manifest_shape::strings(const json_value& value, std::string_view path, asset_entry_budget& count) const {
    if (value.kind() == json_kind::null)
        return;
    kind(value, path, json_kind::array);
    value.for_each_element([&](std::size_t index, const json_value& item) {
        add_entry(count);
        if (item.kind() != json_kind::null &&
            (item.kind() != json_kind::string || item.string().fault != json::text_fault::none))
            fail(item_path(path, index), token_end(item));
    });
}

void manifest_shape::vector(const json_value& value) const {
    auto detail = [&](refusal error, std::string_view path, std::size_t position) {
        error.field_path(path);
        reject(locate(std::move(error), position));
    };
    if (value.kind() != json_kind::object)
        detail(refusal(reason::schema_object_required), "$", token_end(value));
    std::array<bool, 3> seen{};
    value.for_each_member([&](const raw_text& raw, const json_value& member) {
        const auto name = readable_text(raw);
        const auto field = std::ranges::find(vector_fields, name);
        const auto path = member_path("$", name);
        if (field == vector_fields.end())
            detail(refusal(reason::schema_member_unknown), path, member.tokens().position());
        const auto index = static_cast<std::size_t>(field - vector_fields.begin());
        if (seen[index])
            detail(refusal(reason::schema_member_duplicate), path, member.tokens().position());
        seen[index] = true;
        if (member.kind() != json_kind::number)
            detail(refusal(reason::schema_value_required), path, token_end(member));
        const float number = binary32_of(value_reading{scope_, {}}, member);
        if (!std::isfinite(number))
            detail(refusal(reason::value_nonfinite).actual_number(number), path, token_end(member));
    });
    const auto missing = std::ranges::find(seen, false);
    if (missing != seen.end())
        detail(refusal(reason::schema_member_missing),
               member_path("$", vector_fields[static_cast<std::size_t>(missing - seen.begin())]), object_end(value));
}

void manifest_shape::bounds(const json_value& value, std::string_view path) const {
    object(value, path, bounds_fields, 0b11,
           [&](std::size_t, const json_value& member, std::string_view) { vector(member); });
}

void manifest_shape::descriptor(const json_value& value, std::string_view path, asset_entry_budget& count) const {
    if (value.kind() == json_kind::null)
        return;
    object(value, path, descriptor_fields, 0b1011001111110011,
           [&](std::size_t index, const json_value& member, std::string_view at) {
               if (index >= 4 && index <= 7)
                   return strings(member, at, count);
               if (index >= 9 && index <= 11) {
                   if (index == 9 || member.kind() != json_kind::null)
                       bounds(member, at);
                   return;
               }
               if (index == 8)
                   return kind(member, at, json_kind::number);
               if (index == 15)
                   return kind(member, at, json_kind::boolean);
               if (index >= 1 && index <= 3 && member.kind() != json_kind::null)
                   add_entry(count);
               text(member, at);
           });
}

void manifest_shape::resource(const json_value& value, std::string_view path, asset_entry_budget& count) const {
    if (value.kind() == json_kind::null)
        return;
    object(value, path, resource_fields, 0b111, [&](std::size_t index, const json_value& member, std::string_view at) {
        switch (index) {
        case 0:
            if (member.kind() != json_kind::null)
                object(member, at, reference_fields, 0b1111,
                       [&](std::size_t ref_index, const json_value& field, std::string_view ref_path) {
                           ref_index == 3 ? version(field, ref_path) : text(field, ref_path);
                       });
            break;
        case 1: {
            kind(member, at, json_kind::string);
            const auto name = readable_text(member.string());
            if (name.find_first_of("0123456789") != std::string::npos ||
                !read_string_enum(member, enum_type{resource_kind_values, 0, 255}))
                fail(at, token_end(member));
            break;
        }
        default:
            strings(member, at, count);
            break;
        }
    });
}

void manifest_shape::check(const json_value& root, asset_entry_budget& count) const {
    if (root.kind() == json_kind::null)
        refuse_unreadable();
    object(root, "$", manifest_fields, 0b111, [&](std::size_t index, const json_value& member, std::string_view path) {
        if (index == 0)
            return version(member, path);
        if (member.kind() == json_kind::null)
            return;
        kind(member, path, json_kind::array);
        member.for_each_element([&](std::size_t at, const json_value& item) {
            add_entry(count);
            if (index == 1)
                descriptor(item, item_path(path, at), count);
            else
                resource(item, item_path(path, at), count);
        });
    });
}

} // namespace khaoz::worlddata::map::asset_wire
