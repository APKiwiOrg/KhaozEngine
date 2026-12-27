#include "surface_page_json.hpp"

#include <algorithm>
#include <set>

namespace khaoz::worlddata::map::surface_detail {
namespace {

using reason = refusal_reason;
constexpr std::size_t max_depth = 16;

void admit_syntax(std::string_view bytes) {
    std::size_t depth = 0;
    char previous = '\0';
    bool quoted = false;
    bool escaped = false;
    for (const char byte : bytes) {
        if (quoted) {
            if (escaped)
                escaped = false;
            else if (byte == '\\')
                escaped = true;
            else if (byte == '"')
                quoted = false;
            continue;
        }
        if (std::string_view(" \t\r\n").find(byte) != std::string_view::npos)
            continue;
        if (byte == '/' || ((byte == '}' || byte == ']') && previous == ','))
            reject_surface(refusal(reason::schema_malformed));
        if (byte == '{' || byte == '[') {
            if (++depth > max_depth)
                reject_surface(refusal(reason::schema_malformed));
        } else if ((byte == '}' || byte == ']') && depth != 0) {
            --depth;
        }
        quoted = byte == '"';
        previous = byte;
    }
}

struct child_value {
    node key_or_value;
    node value;
};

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
    std::vector<child_value> children;
    std::vector<closed_frame> stack;
    const auto push = [&](node parent) {
        if (parent.kind() == value_kind::null)
            reject_surface(invalid(reason::schema_member_null, path));
        const bool object = parent.kind() == value_kind::object;
        if (parent.size() == 0)
            return;
        stack.push_back({children.size(), 0, parent.size(), path.size(), object, {}});
        if (object) {
            parent.for_each_member_node([&](node name, node value) { children.push_back({name, value}); });
        } else {
            parent.for_each_element([&](std::size_t, node value) { children.push_back({value, value}); });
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
        const auto child = children[frame.base + index];
        if (frame.object) {
            const auto name = child.key_or_value.string();
            path.push_back('.');
            path.append(name);
            if (!frame.names.insert(name).second)
                reject_surface(invalid(reason::schema_member_duplicate, path));
        } else {
            path.push_back('[');
            path.append(std::to_string(index));
            path.push_back(']');
        }
        push(child.value);
    }
}

refusal key_fault(reason code, std::string_view path, const std::optional<std::string>& surface) {
    auto failure = invalid(code, path);
    if (surface)
        failure.surface_id(std::string_view(*surface));
    return failure;
}

std::int64_t read_slot(node value, std::string_view path, const std::optional<std::string>& surface) {
    if (value.kind() != value_kind::string)
        reject_surface(key_fault(reason::schema_value_required, path, surface));
    const auto text = value.string();
    std::int64_t result = 0;
    if (!parse_integer(text, result) || (text.starts_with('0') && text.size() > 1) || text.starts_with("-0"))
        reject_surface(key_fault(reason::schema_int64_malformed, path, surface).actual_text(text));
    return result;
}

} // namespace

void read_page(std::string_view bytes, const std::function<void(node)>& read) {
    if (bytes.empty())
        reject_surface(invalid(reason::value_outside_range, "$").actual_byte_count(0).minimum_integer(1));
    if (bytes.size() > max_surface_page_bytes)
        reject_surface(invalid(reason::work_capacity_exceeded, "$")
                           .actual_byte_count(static_cast<std::int64_t>(bytes.size()))
                           .budget("MaxPageBytes")
                           .limit(max_surface_page_bytes));

    admit_syntax(bytes);
    if (!json::reader::read(bytes, [&](const fp::FpScope&, node root) {
            closed_values(root);
            read(root);
        }))
        reject_surface(refusal(reason::schema_malformed));
}

void members(node object, std::string_view path, std::initializer_list<std::string_view> names) {
    const auto expected = static_cast<std::int64_t>(names.size());
    if (object.kind() != value_kind::object)
        reject_surface(invalid(reason::schema_object_required, path).expected_count(expected));
    if (object.size() != names.size())
        reject_surface(invalid(reason::schema_array_length_mismatch, path)
                           .actual_count(static_cast<std::int64_t>(object.size()))
                           .expected_count(expected));
    for (const auto name : names) {
        if (member(object, name).kind() == value_kind::missing)
            reject_surface(invalid(reason::schema_member_missing, std::string(path) + '.' + std::string(name)));
    }
}

void array(node value, std::size_t limit, std::string_view path) {
    if (value.kind() != value_kind::array)
        reject_surface(invalid(reason::schema_array_required, path));
    if (value.size() > limit)
        reject_surface(invalid(reason::work_capacity_exceeded, path)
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

surface_page_key read_key(node value) {
    std::optional<std::string> surface;
    std::int64_t x = 0;
    std::int64_t z = 0;
    value.for_each_member([&](std::string_view name, node part) {
        if (name == "surfaceId") {
            if (part.kind() != value_kind::string)
                reject_surface(key_fault(reason::schema_value_required, "$.surfaceId", surface));
            surface = part.string();
        } else if (name == "slotX") {
            x = read_slot(part, "$.slotX", surface);
        } else {
            z = read_slot(part, "$.slotZ", surface);
        }
    });
    if (!surface || whitespace(*surface))
        reject_surface(key_fault(reason::schema_value_required, "$.surfaceId", surface));
    return {std::move(*surface), x, z};
}

std::string read_text(node value, std::string_view path) {
    if (value.kind() != value_kind::string || value.fault() != json::text_fault::none)
        reject_surface(invalid(reason::schema_malformed, path));
    return std::string(value.string());
}

bool ordinal_less::operator()(std::string_view a, std::string_view b) const noexcept {
    const auto mismatch = std::ranges::mismatch(a, b);
    if (mismatch.in1 == a.end() || mismatch.in2 == b.end())
        return a.size() < b.size();

    // Supplementary scalars compare as surrogate pairs before BMP U+E000 through U+FFFF.
    const auto rank = [](unsigned char byte) { return byte < 0xeeU ? byte : byte >= 0xf0U ? byte - 2U : byte + 5U; };
    return rank(static_cast<unsigned char>(*mismatch.in1)) < rank(static_cast<unsigned char>(*mismatch.in2));
}

bool key_less::operator()(patch_key_view a, patch_key_view b) const noexcept {
    if (a.surface_id != b.surface_id)
        return ordinal_less{}(a.surface_id, b.surface_id);
    if (a.slot_z != b.slot_z)
        return a.slot_z < b.slot_z;
    return a.slot_x < b.slot_x;
}

bool whitespace(std::string_view text) noexcept {
    while (!text.empty()) {
        if (std::string_view(" \t\n\v\f\r").find(text.front()) != std::string_view::npos) {
            text.remove_prefix(1);
            continue;
        }
        constexpr std::string_view spaces[] = {
            "\xc2\x85",     "\xc2\xa0",     "\xe1\x9a\x80", "\xe2\x80\xa8",
            "\xe2\x80\xa9", "\xe2\x80\xaf", "\xe2\x81\x9f", "\xe3\x80\x80",
        };
        if (const auto matched = std::ranges::find_if(spaces, [&](auto space) { return text.starts_with(space); });
            matched != std::end(spaces)) {
            text.remove_prefix(matched->size());
            continue;
        }
        if (text.starts_with("\xe2\x80") && text.size() >= 3 && static_cast<unsigned char>(text[2]) >= 0x80 &&
            static_cast<unsigned char>(text[2]) <= 0x8a) {
            text.remove_prefix(3);
            continue;
        }
        return false;
    }
    return true;
}

} // namespace khaoz::worlddata::map::surface_detail
