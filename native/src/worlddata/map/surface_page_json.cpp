#include "surface_page_json.hpp"

#include <algorithm>
#include <cstdint>
#include <set>

namespace khaoz::worlddata::map::surface_detail {
namespace {

using reason = refusal_reason;
struct closed_frame {
    std::size_t base;
    std::size_t next;
    std::size_t count;
    std::size_t path_length;
    bool object;
    std::set<std::string_view> names;
};

void closed_values(node root) {
    std::string path = "$";
    std::vector<node> children; // An object keeps a name before each value, an array the values only.
    std::vector<closed_frame> stack;
    const auto push = [&](node parent) {
        if (parent.kind() == value_kind::null)
            reject(invalid(reason::schema_member_null, path));
        const bool object = parent.kind() == value_kind::object;
        if (parent.size() == 0)
            return;
        if (stack.empty())
            children.reserve(parent.size() * (object ? 2 : 1));
        stack.push_back({children.size(), 0, parent.size(), path.size(), object, {}});
        if (object) {
            parent.for_each_member_node([&](node name, node value) {
                children.push_back(name);
                children.push_back(value);
            });
        } else {
            parent.for_each_element([&](std::size_t, node value) { children.push_back(value); });
        }
    };

    push(root);
    while (!stack.empty()) {
        auto& frame = stack.back();
        path.resize(frame.path_length);
        if (frame.next == frame.count) {
            children.erase(children.begin() + static_cast<std::ptrdiff_t>(frame.base), children.end());
            stack.pop_back();
            continue;
        }
        const auto index = frame.next++;
        const auto slot = frame.base + (frame.object ? index * 2 : index);
        const auto value = children[frame.object ? slot + 1 : slot];
        if (frame.object) {
            const auto name = children[slot].string();
            path.push_back('.');
            path.append(name);
            if (!frame.names.insert(name).second)
                reject(invalid(reason::schema_member_duplicate, path));
        } else {
            path.push_back('[');
            path.append(std::to_string(index));
            path.push_back(']');
        }
        push(value);
    }
}

refusal key_fault(reason code, std::string_view path, const std::optional<std::string>& surface) {
    auto failure = invalid(code, path);
    if (surface)
        failure.surface_id(std::string_view(*surface));
    return failure;
}

// C#'s key converter reports a text it cannot decode at the key, not at the member.
std::string_view key_text(node value, std::string_view key_path) {
    if (value.fault() != json::text_fault::none)
        reject(invalid(reason::schema_malformed, key_path));
    return value.string();
}

enum class slot_axis : std::uint8_t { x, z };

std::int64_t read_slot(node value, std::string_view key_path, slot_axis axis,
                       const std::optional<std::string>& surface) {
    const std::string_view path = axis == slot_axis::x ? "$.slotX" : "$.slotZ";
    if (value.kind() != value_kind::string)
        reject(key_fault(reason::schema_value_required, path, surface));
    const auto text = key_text(value, key_path);
    const auto result = canonical_int64(text);
    if (!result)
        reject(key_fault(reason::schema_int64_malformed, path, surface).actual_text(text));
    return *result;
}

} // namespace

void read_page(std::string_view bytes, const std::function<void(node)>& read) {
    if (bytes.empty())
        reject(invalid(reason::value_outside_range, "$").actual_byte_count(0).minimum_integer(1));
    if (bytes.size() > max_surface_page_bytes)
        reject(invalid(reason::work_capacity_exceeded, "$")
                   .actual_byte_count(static_cast<std::int64_t>(bytes.size()))
                   .budget("MaxPageBytes")
                   .limit(max_surface_page_bytes));

    if (!json::reader::read(bytes,
                            [&](const fp::FpScope&, node root) {
                                closed_values(root);
                                read(root);
                            },
                            {.strict = true, .max_depth = 16}))
        reject(refusal(reason::schema_malformed));
}

void members(node object, std::string_view path, std::initializer_list<std::string_view> names) {
    const auto expected = static_cast<std::int64_t>(names.size());
    if (object.kind() != value_kind::object)
        reject(invalid(reason::schema_object_required, path).expected_count(expected));
    if (object.size() != names.size())
        reject(invalid(reason::schema_array_length_mismatch, path)
                   .actual_count(static_cast<std::int64_t>(object.size()))
                   .expected_count(expected));
    for (const auto name : names) {
        if (!find_member(object, name))
            reject(invalid(reason::schema_member_missing, std::string(path) + '.' + std::string(name)));
    }
}

void array(node value, std::size_t limit, std::string_view path) {
    if (value.kind() != value_kind::array)
        reject(invalid(reason::schema_array_required, path));
    if (value.size() > limit)
        reject(invalid(reason::work_capacity_exceeded, path)
                   .actual_count(static_cast<std::int64_t>(value.size()))
                   .budget(limit == max_surface_page_entries ? "MaxEntries" : "MaxMetadataEntries")
                   .limit(static_cast<std::int64_t>(limit)));
}

void rectangle_members(node value, std::string_view path) {
    members(value, path, {"minX", "minZ", "maxXExclusive", "maxZExclusive"});
}

void key_members(node value, std::string_view path) { members(value, path, {"surfaceId", "slotX", "slotZ"}); }

surface_slot_rect read_rectangle(node value, const std::string& path) {
    surface_slot_rect result{};
    value.for_each_member([&](std::string_view name, node part) {
        const auto read = [&] { return read_integer<std::int64_t>(part, path + '.' + std::string(name)); };
        if (name == "minX")
            result.min_x = read();
        else if (name == "minZ")
            result.min_z = read();
        else if (name == "maxXExclusive")
            result.max_x = read();
        else
            result.max_z = read();
    });
    return result;
}

surface_page_key read_key(node value, std::string_view path) {
    std::optional<std::string> surface;
    std::int64_t x = 0;
    std::int64_t z = 0;
    value.for_each_member([&](std::string_view name, node part) {
        if (name == "surfaceId") {
            if (part.kind() != value_kind::string)
                reject(key_fault(reason::schema_value_required, "$.surfaceId", surface));
            surface = key_text(part, path);
        } else if (name == "slotX") {
            x = read_slot(part, path, slot_axis::x, surface);
        } else {
            z = read_slot(part, path, slot_axis::z, surface);
        }
    });
    if (!surface || blank(*surface))
        reject(key_fault(reason::schema_value_required, "$.surfaceId", surface));
    return {std::move(*surface), x, z};
}

std::string read_text(node value, std::string_view path) {
    if (value.kind() != value_kind::string || value.fault() != json::text_fault::none)
        reject(invalid(reason::schema_malformed, path));
    return std::string(value.string());
}

bool key_less::operator()(patch_key_view a, patch_key_view b) const noexcept { return key_compare(a, b) < 0; }

} // namespace khaoz::worlddata::map::surface_detail
