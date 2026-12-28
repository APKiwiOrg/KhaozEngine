#include "map_prefab_cases.hpp"

#include "map_json_damage.hpp"
#include "worlddata/map/json_value.hpp"

#include <algorithm>
#include <array>
#include <fstream>
#include <stdexcept>
#include <utility>

namespace map_prefab_cases {
namespace {

using namespace khaoz::worlddata::map;
using namespace map_trace;

constexpr std::array<std::string_view, 7> ids{"a", "z", "a", "Z", R"(\ud800\udc00)", R"(\ue000)", R"(a\u002Bb)"};
constexpr std::array<std::string_view, 8> numbers{
    "0.0", "-0e0", "1e0", "-3", "65536.125", "0.3333333333333333", "1.000000059604644775390625", "1e-45"};

tree varied(const json_value& value, std::string_view label, dice& roll) {
    switch (value.kind()) {
    case json_kind::object: {
        std::vector<member> members;
        value.for_each_member([&](const raw_text& raw_name, const json_value& child) {
            const auto name = raw_name.decoded().value();
            members.push_back({"\"" + name + "\"", varied(child, name, roll)});
        });
        shuffle(roll, members);
        return {'{', {}, std::move(members)};
    }
    case json_kind::array: {
        std::vector<tree> items;
        value.for_each_element(
            [&](std::size_t, const json_value& child) { items.push_back(varied(child, label, roll)); });
        if (label == "vertices" || label == "slotCells")
            return array(std::move(items));
        shuffle(roll, items);
        if (label == "transfers" || label == "attachments" || label == "overrides" || label == "entries")
            items.resize(roll.below(items.size() + 1));
        else if (!items.empty() && roll.below(7) == 0 && label != "records")
            items.pop_back();
        return array(std::move(items));
    }
    case json_kind::string:
        if (label == "id" || label == "ownerId" || label == "worldId" || label == "path" || label == "key")
            return text(pick(roll, ids));
        return text(value.string().raw);
    case json_kind::number:
        if (label == "x" || label == "y" || label == "z" || label == "yawRadians" || label == "aboveY")
            return raw(pick(roll, numbers));
        return raw(value.number());
    case json_kind::boolean:
        return raw(value.boolean() ? "true" : "false");
    case json_kind::null:
        return raw("null");
    }
    throw std::logic_error("unreachable test JSON kind");
}

std::string_view block_name(std::string_view name) {
    if (name == "transforms")
        return "nativeResourceTransforms";
    if (name == "intent")
        return "buildingIntent";
    return "prefabs";
}

} // namespace

std::vector<sample> bases() {
    std::ifstream file("fixtures/map/prefab-roots.tsv");
    if (!file)
        throw std::runtime_error("cannot open prefab cases");
    std::vector<sample> rows;
    for (std::string line; std::getline(file, line);) {
        if (line.ends_with('\r'))
            line.pop_back();
        const auto tab = line.find('\t');
        rows.push_back({line.substr(0, tab), line.substr(tab + 1)});
    }
    return rows;
}

std::string input(const sample& base, std::string_view kind, std::uint32_t index) {
    dice roll{index + 0x165667b1U};
    auto root = varied(json_value::document(base.bytes), "", roll);
    const auto label = std::string("\"").append(block_name(base.name)).append("\"");
    auto& block = std::ranges::find(root.items, label, &member::name)->value;
    if (kind == "member")
        for (std::uint32_t edit = 0; edit <= index % 3; ++edit)
            damage_member(block, roll, "");
    if (kind == "byte") {
        auto bytes = serialize(block);
        for (std::uint32_t edit = 0; edit <= index % 3; ++edit)
            damage_bytes(bytes, roll, static_cast<byte_damage>((index / 3 + edit) % 5));
        block = raw(bytes);
    }
    return serialize(root);
}

} // namespace map_prefab_cases
