#include "map_json_damage.hpp"

#include <algorithm>
#include <array>

namespace map_trace {
namespace {

std::string repeated(std::string_view part, std::size_t count) {
    std::string result;
    for (std::size_t i = 0; i < count; ++i)
        result += part;
    return result;
}

/// Values that C# and C++ could read differently.
const std::vector<std::string>& traps() {
    static const std::vector<std::string> values = {"null",
                                                    "[]",
                                                    "{}",
                                                    R"("")",
                                                    R"(" ")",
                                                    R"("\ud800")",
                                                    R"("x\udc00")",
                                                    R"("\u2003")",
                                                    "1.0",
                                                    "1e2",
                                                    "-0",
                                                    "-1",
                                                    "255",
                                                    "256",
                                                    "65536",
                                                    "2147483648",
                                                    "true",
                                                    R"("0")",
                                                    R"("+1")",
                                                    R"("01")",
                                                    R"("-0")",
                                                    R"("nope")",
                                                    "\"\xe2\x80\x8b\"",
                                                    '"' + repeated("q", 200) + '"',
                                                    '"' + repeated("\xc3\xa9", 99) + '"',
                                                    R"("\u0000")",
                                                    R"("\u001f")",
                                                    "[0]",
                                                    "[null]",
                                                    R"({"a":1})",
                                                    "3",
                                                    "5",
                                                    "0",
                                                    R"("9223372036854775808")",
                                                    " 1 ",
                                                    "65"};
    return values;
}

/// Names that are unknown, escaped, long, close to a known one or impossible to decode.
const std::vector<std::string>& wrong_names() {
    static const std::vector<std::string> values = {
        R"("zz")",        R"("a.b")",      R"("a\u2028")",   R"("")",       '"' + repeated("k", 193) + '"',
        R"("Type")",      R"("\u0069d")",  R"("typ\u0065")", R"("\ud800")", R"("bad\ud800")",
        R"("typ\ud800")", R"("id\udc00")", "\"b\xff\""};
    return values;
}

tree trap(dice& roll) { return raw(traps()[roll.below(traps().size())]); }

void collect(tree& node, std::vector<tree*>& found) {
    if (node.shape == '{' || (node.shape == '[' && !node.items.empty()))
        found.push_back(&node);
    for (auto& item : node.items)
        collect(item.value, found);
}

auto position(tree& node, std::size_t index) { return node.items.begin() + static_cast<std::ptrdiff_t>(index); }

void add_member(tree& target, dice& roll) {
    const auto name = wrong_names()[roll.below(wrong_names().size())];
    auto value = trap(roll);
    target.items.insert(position(target, roll.below(target.items.size() + 1)), {name, std::move(value)});
}

void damage_object(tree& target, dice& roll) {
    if (target.items.empty()) {
        add_member(target, roll);
        return;
    }
    const auto at = roll.below(target.items.size());
    switch (roll.below(6)) {
    case 0: {
        const auto chosen = roll.below(traps().size() + 1);
        member copy{target.items[at].name, chosen == traps().size() ? target.items[at].value : raw(traps()[chosen])};
        target.items.insert(position(target, roll.below(target.items.size() + 1)), std::move(copy));
        break;
    }
    case 1:
        add_member(target, roll);
        break;
    case 2:
        target.items.erase(position(target, at));
        break;
    case 3:
        target.items[at].name = wrong_names()[roll.below(wrong_names().size())];
        break;
    case 4:
        std::swap(target.items[at], target.items[roll.below(target.items.size())]);
        break;
    default:
        target.items[at].value = trap(roll);
        break;
    }
}

void damage_array(tree& target, dice& roll) {
    const auto at = roll.below(target.items.size());
    switch (roll.below(4)) {
    case 0: {
        const member copy = target.items[at];
        target.items.insert(position(target, at), copy);
        break;
    }
    case 1:
        target.items.erase(position(target, at));
        break;
    case 2:
        target.items[at].value = trap(roll);
        break;
    default:
        std::swap(target.items[at], target.items[roll.below(target.items.size())]);
        break;
    }
}

void append(std::string& result, const tree& value) {
    if (value.shape == 'v') {
        result += value.token;
        return;
    }
    result += value.shape;
    bool first = true;
    for (const auto& item : value.items) {
        if (!first)
            result += ',';
        first = false;
        if (value.shape == '{')
            result.append(item.name).append(":");
        append(result, item.value);
    }
    result += value.shape == '{' ? '}' : ']';
}

} // namespace

std::uint32_t next(std::uint32_t seed) noexcept {
    seed ^= seed << 13U;
    seed ^= seed >> 17U;
    return seed ^ (seed << 5U);
}

tree raw(std::string_view token) { return {'v', std::string(token), {}}; }

tree text(std::string_view content) { return {'v', std::string("\"").append(content).append("\""), {}}; }

tree number(std::int64_t value) { return raw(std::to_string(value)); }

tree object(std::vector<std::pair<std::string_view, tree>> members) {
    tree result{'{', {}, {}};
    for (auto& [name, value] : members)
        result.items.push_back({std::string("\"").append(name).append("\""), std::move(value)});
    return result;
}

tree array(std::vector<tree> items) {
    tree result{'[', {}, {}};
    for (auto& value : items)
        result.items.push_back({{}, std::move(value)});
    return result;
}

std::string serialize(const tree& value) {
    std::string result;
    append(result, value);
    return result;
}

void damage_member(tree& root, dice& roll, std::string_view focus) {
    std::vector<tree*> found;
    if (roll.below(2) == 0) {
        const auto wanted = std::string("\"").append(focus).append("\"");
        for (auto& item : root.items) {
            if (item.name == wanted)
                collect(item.value, found);
        }
    }
    if (found.empty())
        collect(root, found);
    if (found.empty())
        return;
    auto& target = *found[roll.below(found.size())];
    if (target.shape == '{')
        damage_object(target, roll);
    else
        damage_array(target, roll);
}

void damage_bytes(std::string& bytes, dice& roll, byte_damage kind) {
    if (bytes.empty())
        return;
    const auto at = roll.below(bytes.size());
    switch (kind) {
    case byte_damage::flip:
        bytes[at] = static_cast<char>(static_cast<unsigned char>(bytes[at]) ^ (roll.below(255) + 1));
        break;
    case byte_damage::remove:
        bytes.erase(at, roll.below(15) + 1);
        break;
    case byte_damage::move: {
        const auto moved = bytes[at];
        const auto to = roll.below(bytes.size());
        bytes.erase(at, 1).insert(to, 1, moved);
        break;
    }
    case byte_damage::repeat: {
        const auto piece = bytes.substr(at, roll.below(40) + 1);
        bytes.insert(roll.below(bytes.size()), piece);
        break;
    }
    case byte_damage::cut:
        bytes.resize(at);
        break;
    }
}

} // namespace map_trace
