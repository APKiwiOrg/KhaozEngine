#include "member_check.hpp"

#include "member_name.hpp"
#include "typed_value.hpp"

#include "../common/ordinal_fold.hpp"

#include <algorithm>
#include <array>
#include <deque>
#include <span>
#include <string>
#include <vector>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

enum schema_flag : std::uint8_t { none = 0, closed = 1, nullable = 2, properties = 4, skip = 8 };
enum class type_filter : std::uint8_t { any, null_type, array, object };
enum class constant_kind : std::uint8_t { string, number };

constexpr schema_flag operator|(schema_flag left, schema_flag right) noexcept {
    return static_cast<schema_flag>(static_cast<std::uint8_t>(left) | static_cast<std::uint8_t>(right));
}

struct schema_node {
    schema_flag flags;
    type_filter filter;
    int items;
    int constant;

    [[nodiscard]] bool has(schema_flag flag) const noexcept {
        return (static_cast<std::uint8_t>(flags) & static_cast<std::uint8_t>(flag)) != 0;
    }
};

struct schema_edge {
    int node;
    std::string_view name;
    int child;
};

struct schema_name {
    int node;
    std::string_view name;
};

struct schema_alternative {
    int node;
    int child;
};

struct schema_constant {
    constant_kind kind;
    std::string_view text;
};

// Rows are written in the order the generator meets them, so a node's rows are not contiguous.
constexpr auto nodes = [] {
    constexpr auto count = std::to_array<int>({
#define KHAOZ_SCHEMA_NODE(index, flags, filter, items, constant) index,
#include "root_schema.inc"
    });
    std::array<schema_node, count.size()> table{};
#define KHAOZ_SCHEMA_NODE(index, flags, filter, items, constant)                                                       \
    table[index] = {flags, type_filter::filter, items, constant};
#include "root_schema.inc"
    return table;
}();

constexpr auto edges = std::to_array<schema_edge>({
#define KHAOZ_SCHEMA_PROPERTY(node, name, child) {node, name, child},
#include "root_schema.inc"
});

struct property_index {
    std::array<schema_edge, edges.size()> rows{};
    std::array<std::size_t, nodes.size() + 1> offsets{};

    constexpr property_index() {
        for (const auto& edge : edges)
            ++offsets[static_cast<std::size_t>(edge.node) + 1];
        for (std::size_t index = 1; index < offsets.size(); ++index)
            offsets[index] += offsets[index - 1];
        auto next = offsets;
        for (const auto& edge : edges)
            rows[next[static_cast<std::size_t>(edge.node)]++] = edge;
    }

    [[nodiscard]] std::span<const schema_edge> for_node(int node) const {
        const auto index = static_cast<std::size_t>(node);
        return std::span(rows).subspan(offsets[index], offsets[index + 1] - offsets[index]);
    }
};

constexpr property_index properties_by_node;

constexpr auto required = std::to_array<schema_name>({
#define KHAOZ_SCHEMA_REQUIRED(node, name) {node, name},
#include "root_schema.inc"
});

constexpr auto one_of = std::to_array<schema_alternative>({
#define KHAOZ_SCHEMA_ONE_OF(node, child) {node, child},
#include "root_schema.inc"
});

constexpr auto any_of = std::to_array<schema_alternative>({
#define KHAOZ_SCHEMA_ANY_OF(node, child) {node, child},
#include "root_schema.inc"
});

constexpr auto has_alternatives = [] {
    std::array<bool, nodes.size()> found{};
    for (const auto& entry : one_of)
        found[static_cast<std::size_t>(entry.node)] = true;
    for (const auto& entry : any_of)
        found[static_cast<std::size_t>(entry.node)] = true;
    return found;
}();

constexpr auto constants = std::to_array<schema_constant>({
#define KHAOZ_SCHEMA_CONSTANT(index, kind, text) {constant_kind::kind, text},
#include "root_schema.inc"
});

struct schema_roots {
    int document;
    int manifest;
};

constexpr schema_roots roots =
#define KHAOZ_SCHEMA_ROOTS(document, manifest) schema_roots{document, manifest};
#include "root_schema.inc"

    constexpr std::array<std::string_view, 12> native_blocks{
        "playableBounds", "nativeAssets",   "resolverIdentity", "supportRecipe",
        "surfaces",       "surfacePatches", "surfaceStorage",   "water",
        "foliage",        "prefabs",        "buildingIntent",   "nativeResourceTransforms"};

const schema_edge* property_of(int node, std::string_view name) {
    const auto properties = properties_by_node.for_node(node);
    const auto found =
        std::ranges::find_if(properties, [&](const schema_edge& edge) { return same_member_name(edge.name, name); });
    return found == properties.end() ? nullptr : &*found;
}

struct decimal {
    bool negative = false;
    std::string digits;
    std::int64_t exponent = 0;

    bool operator==(const decimal&) const = default;
};

/// A JSON number without its leading and trailing zeros, since .NET compares numbers by their exact value.
decimal decimal_of(std::string_view text) {
    decimal result;
    result.negative = text.starts_with('-');
    std::size_t at = result.negative ? 1 : 0;
    bool fraction = false;
    for (; at < text.size() && text[at] != 'e' && text[at] != 'E'; ++at) {
        if (text[at] == '.') {
            fraction = true;
            continue;
        }
        if (fraction)
            --result.exponent;
        if (!result.digits.empty() || text[at] != '0')
            result.digits.push_back(text[at]);
    }
    if (at < text.size()) {
        constexpr std::int64_t limit = std::int64_t{1'099'511'627'776};
        std::int64_t magnitude = 0;
        ++at;
        const bool below = at < text.size() && text[at] == '-';
        for (; at < text.size(); ++at)
            if (text[at] >= '0' && text[at] <= '9')
                magnitude = std::min(limit, magnitude * 10 + (text[at] - '0'));
        result.exponent += below ? -magnitude : magnitude;
    }
    while (!result.digits.empty() && result.digits.back() == '0') {
        result.digits.pop_back();
        ++result.exponent;
    }
    return result.digits.empty() ? decimal{} : result;
}

bool scalar(json_kind kind) noexcept { return kind != json_kind::object && kind != json_kind::array; }

bool equals_constant(int constant, const json_value& actual) {
    const auto& expected = constants[static_cast<std::size_t>(constant)];
    if (expected.kind == constant_kind::string)
        return actual.kind() == json_kind::string && readable_text(actual.string()) == expected.text;
    return actual.kind() == json_kind::number && decimal_of(actual.number()) == decimal_of(expected.text);
}

bool constants_match(const json_value& value, int node) {
    return std::ranges::all_of(properties_by_node.for_node(node), [&](const schema_edge& edge) {
        const int constant = nodes[static_cast<std::size_t>(edge.child)].constant;
        if (constant < 0)
            return true;
        const auto actual = member_named(value, edge.name);
        return actual && equals_constant(constant, *actual);
    });
}

class member_check {
  public:
    void check(const json_value& value, int index, bool native) {
        const auto& node = nodes[static_cast<std::size_t>(index)];
        if (node.has(skip))
            return;
        const auto kind = value.kind();
        if (kind == json_kind::null) {
            if (native && !node.has(nullable))
                reject(refusal(reason::schema_member_null).field_path(std::string_view(path_)));
            return;
        }
        if (has_alternatives[static_cast<std::size_t>(index)]) {
            check_union(value, one_of, index, native);
            check_union(value, any_of, index, native);
        }
        if (kind == json_kind::array && node.items >= 0) {
            const bool several = has_alternatives[static_cast<std::size_t>(node.items)];
            value.for_each_element([&](std::size_t element, const json_value& child) {
                // Most elements of a map are numbers, and the schema says no more about them.
                if (!several && scalar(child.kind()) && child.kind() != json_kind::null)
                    return;
                const auto length = path_.size();
                path_.append("[").append(std::to_string(element)).append("]");
                check(child, node.items, native);
                path_.resize(length);
            });
        }
        if (kind == json_kind::object && node.has(properties))
            check_properties(value, index, native);
    }

    void check_tile(const json_value& root) {
        const auto terrain = property_of(roots.document, "terrainOverrides")->child;
        const schema_edge* sculpt = nullptr;
        for (const auto& alternative : one_of)
            if (alternative.node == terrain)
                if (const auto* tiles = property_of(alternative.child, "tiles"))
                    sculpt = tiles;
        root.for_each_member([&](const raw_text& raw, const json_value& value) {
            const auto name = readable_text(raw);
            if (same_member_name(name, "$schema"))
                return;
            const auto length = path_.size();
            append_property(path_, name);
            if (same_member_name(name, "sculpt")) {
                check(value, sculpt->child, false);
            } else if (same_member_name(name, "placements") || same_member_name(name, "spawns") ||
                       same_member_name(name, "playerSpawns")) {
                check(value, property_of(roots.document, name)->child, false);
            } else {
                reject(refusal(reason::schema_member_unknown).field_path(std::string_view(path_)));
            }
            path_.resize(length);
        });
    }

  private:
    void check_properties(const json_value& value, int index, bool native) {
        if (native) {
            for (const auto& entry : required) {
                if (entry.node == index && !member_named(value, entry.name)) {
                    auto path = path_;
                    append_property(path, entry.name);
                    reject(refusal(reason::schema_member_missing).field_path(std::string_view(path)));
                }
            }
        }
        const bool is_closed = nodes[static_cast<std::size_t>(index)].has(closed);
        value.for_each_member([&](const raw_text& raw, const json_value& child) {
            const auto name = readable_text(raw);
            const auto length = path_.size();
            if (const auto* const declared = property_of(index, name)) {
                const bool block = (index == roots.document || index == roots.manifest) &&
                                   std::ranges::any_of(native_blocks, [&](std::string_view entry) {
                                       return same_member_name(entry, name);
                                   });
                append_property(path_, name);
                check(child, declared->child, native || block || same_member_name(name, "supportBinding"));
            } else if (is_closed) {
                append_property(path_, name);
                reject(refusal(reason::schema_member_unknown).field_path(std::string_view(path_)));
            }
            path_.resize(length);
        });
    }

    // The first admitted shape is checked. A later object shape whose constants all match is preferred.
    void check_union(const json_value& value, std::span<const schema_alternative> alternatives, int index,
                     bool native) {
        const bool object = value.kind() == json_kind::object;
        int first = -1;
        int matched = -1;
        for (const auto& alternative : alternatives) {
            if (alternative.node != index)
                continue;
            const auto& candidate = nodes[static_cast<std::size_t>(alternative.child)];
            if (candidate.filter == type_filter::null_type ||
                (candidate.filter == type_filter::array && value.kind() != json_kind::array) ||
                (candidate.filter == type_filter::object && !object))
                continue;
            if (!candidate.has(properties)) {
                first = first < 0 ? alternative.child : first;
                break;
            }
            if (!object)
                continue;
            const auto* const type = property_of(alternative.child, "type");
            const int expected = type == nullptr ? -1 : nodes[static_cast<std::size_t>(type->child)].constant;
            if (expected >= 0) {
                const auto actual = member_named(value, "type");
                if (!actual || !equals_constant(expected, *actual))
                    continue;
            }
            first = first < 0 ? alternative.child : first;
            if (expected < 0 && constants_match(value, alternative.child)) {
                matched = alternative.child;
                break;
            }
        }
        if (first < 0)
            return;
        const bool shaped = nodes[static_cast<std::size_t>(first)].has(properties);
        check(value, shaped && matched >= 0 ? matched : first, native);
    }

    std::string path_ = "$";
};

bool plain(std::string_view name) {
    return std::ranges::all_of(name, [](char unit) { return static_cast<unsigned char>(unit) < 0x80; });
}

/// Every name in its one spelling without case, so that no comparison folds a letter again.
bool repeats_folded(std::span<const std::string_view> names) {
    std::string text;
    std::vector<std::size_t> ends;
    ends.reserve(names.size());
    for (const auto name : names) {
        text.append(folded_member_name(name));
        ends.push_back(text.size());
    }
    std::vector<std::string_view> folded;
    folded.reserve(names.size());
    std::size_t start = 0;
    for (const auto end : ends) {
        folded.push_back(std::string_view(text).substr(start, end - start));
        start = end;
    }
    std::ranges::sort(folded);
    return std::ranges::adjacent_find(folded) != folded.end();
}

bool repeats(std::vector<std::string_view>& names) {
    if (!std::ranges::all_of(names, plain))
        return repeats_folded(names);
    std::ranges::sort(names, member_name_before);
    return std::ranges::adjacent_find(names, same_member_name) != names.end();
}

// C# reads the names in order and fails on the first that repeats or that it cannot read. The names are held as
// views, so that a large object costs little memory beside the file.
void require_distinct_names(const json_value& value, std::string_view path) {
    std::vector<std::string_view> names;
    std::deque<std::string> decoded;
    bool unreadable = false;
    value.for_each_member([&](const raw_text& raw, const json_value&) {
        if (unreadable)
            return;
        if (raw.fault == json::text_fault::none && !raw.escaped)
            names.push_back(raw.raw);
        else if (auto text = raw.decoded())
            names.emplace_back(decoded.emplace_back(*std::move(text)));
        else
            unreadable = true;
    });
    if (repeats(names))
        reject(refusal(reason::schema_member_duplicate).field_path(path));
    if (unreadable)
        refuse_unreadable();
}

void require_unique(const json_value& value, std::string& path) {
    const auto length = path.size();
    if (value.kind() == json_kind::array) {
        value.for_each_element([&](std::size_t index, const json_value& child) {
            if (scalar(child.kind()))
                return;
            path.append("[").append(std::to_string(index)).append("]");
            require_unique(child, path);
            path.resize(length);
        });
        return;
    }
    if (value.kind() != json_kind::object)
        return;
    require_distinct_names(value, path);
    value.for_each_member([&](const raw_text& raw, const json_value& child) {
        append_property(path, readable_text(raw));
        require_unique(child, path);
        path.resize(length);
    });
}

} // namespace

void require_unique_members(const json_value& root) {
    std::string path = "$";
    require_unique(root, path);
}

void check_members(const json_value& root, bool manifest) {
    const int start = manifest ? roots.manifest : roots.document;
    member_check{}.check(root, start, false);
}

void check_tile_members(const json_value& root) { member_check{}.check_tile(root); }

} // namespace khaoz::worlddata::map
