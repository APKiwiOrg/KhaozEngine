#include "map_water_cases.hpp"

#include "map_json_damage.hpp"

#include <array>
#include <utility>
#include <vector>

namespace map_water_cases {
namespace {

using namespace map_trace;

constexpr std::uint32_t seed = 0x9d217eb5;
constexpr std::array<std::string_view, 5> keys{"z", "a", R"(\ue000)", R"(\ud83d\ude00)", "qx"};
constexpr std::array<std::string_view, 5> scales{"1", "0.25", "6.25e-1", "0.5000000298023223876953125", "1e-45"};
constexpr std::array<std::string_view, 5> heights{"-0", "1e1", "-0.125", "104.1", "0.5000000298023223876953125"};
constexpr std::array<std::string_view, 5> slots{"0", "-112", "99", "-9223372036854775808", "9223372036854775807"};

tree shuffled(dice& roll, std::vector<std::pair<std::string_view, tree>> fields) {
    shuffle(roll, fields);
    return object(std::move(fields));
}

tree medium(dice& roll, std::string_view key) {
    return shuffled(roll, {{"key", text(key)}, {"kind", text("Water")}, {"wadeSpeedScale", raw(pick(roll, scales))}});
}

tree decimal(int value) { return text(std::to_string(value)); }

tree unit(dice& roll) {
    return shuffled(roll, {{"numerator", number(1)}, {"denominator", number(static_cast<int>(roll.below(16)) + 1)}});
}

tree rect(dice& roll, int x) {
    return shuffled(roll,
                    {{"minX", decimal(x)}, {"minZ", decimal(-3)}, {"maxX", decimal(x + 2)}, {"maxZ", decimal(-1)}});
}

tree vertex(dice& roll, int x, int z, int d) {
    return shuffled(roll, {{"x", decimal(x * d)}, {"z", decimal(z * d)}, {"d", number(d)}});
}

tree ring(dice& roll, int x) {
    const auto d = static_cast<int>(roll.below(255)) + 1;
    std::vector<tree> vertices{vertex(roll, x, 1, d), vertex(roll, x + 2, 1, d), vertex(roll, x, 3, d)};
    if (roll.below(2) != 0)
        std::swap(vertices.front(), vertices.back());
    return shuffled(roll, {{"vertices", array(std::move(vertices))}});
}

tree domain(dice& roll, int index) {
    auto rect_count = static_cast<int>(roll.below(3));
    const auto ring_count = static_cast<int>(roll.below(3));
    if (rect_count + ring_count == 0)
        rect_count = 1;
    const auto x = 12 * index;
    std::vector<tree> rects;
    std::vector<tree> rings;
    rects.reserve(static_cast<std::size_t>(rect_count));
    rings.reserve(static_cast<std::size_t>(ring_count));
    for (int i = 0; i < rect_count; ++i)
        rects.push_back(rect(roll, x + 3 * i));
    for (int i = 0; i < ring_count; ++i)
        rings.push_back(ring(roll, x + 3 * i));
    shuffle(roll, rects);
    shuffle(roll, rings);
    auto frame = shuffled(roll, {{"cellUnitMetres", unit(roll)},
                                 {"heightUnitMetres", unit(roll)},
                                 {"rowDirection", text(roll.below(2) == 0 ? "PositiveZ" : "NegativeZ")},
                                 {"datum", text("WorldY0")}});
    return shuffled(
        roll, {{"frame", std::move(frame)}, {"rects", array(std::move(rects))}, {"rings", array(std::move(rings))}});
}

tree cover(dice& roll, std::size_t body, std::size_t index) {
    const auto surface = std::string("surface-").append(pick(roll, keys));
    auto anchor = shuffled(
        roll, {{"surfaceId", text(surface)}, {"slotX", text(pick(roll, slots))}, {"slotZ", text(pick(roll, slots))}});
    const auto id = std::string("space-").append(std::to_string(body)).append("-").append(std::to_string(index));
    return shuffled(roll, {{"id", text(id)}, {"anchor", std::move(anchor)}});
}

tree body(dice& roll, std::size_t index, std::string_view medium_key) {
    auto extent = domain(roll, static_cast<int>(index));
    const auto cover_count = roll.below(4) + 1;
    std::vector<tree> covers;
    covers.reserve(cover_count);
    for (std::size_t i = 0; i < cover_count; ++i)
        covers.push_back(cover(roll, index, i));
    shuffle(roll, covers);
    const auto id = std::string("body-").append(keys[index]);
    std::vector<std::pair<std::string_view, tree>> fields{
        {"id", text(id)},
        {"surfaceY", raw(pick(roll, heights))},
        {"medium", text(medium_key)},
        {"renderMaterial", text(std::string("material-").append(pick(roll, keys)))},
        {"domain", std::move(extent)},
        {"covers", array(std::move(covers))}};
    if (roll.below(2) != 0)
        fields.emplace_back("displayName", text(pick(roll, keys)));
    return shuffled(roll, std::move(fields));
}

tree root(dice& roll, bool rich) {
    const auto media_count = rich ? roll.below(4) + 2 : roll.below(6);
    const auto body_count = media_count == 0 ? 0 : rich ? roll.below(4) + 2 : roll.below(6);
    std::vector<tree> media;
    std::vector<tree> bodies;
    media.reserve(media_count);
    bodies.reserve(body_count);
    for (std::size_t i = 0; i < media_count; ++i)
        media.push_back(medium(roll, keys[i]));
    for (std::size_t i = 0; i < body_count; ++i)
        bodies.push_back(body(roll, i, keys[roll.below(media_count)]));
    shuffle(roll, media);
    shuffle(roll, bodies);
    auto water = shuffled(roll, {{"media", array(std::move(media))}, {"bodies", array(std::move(bodies))}});
    return object({{"formatVersion", number(9)},
                   {"id", text("water-fixture")},
                   {"bounds", raw(R"({"minX":0,"minZ":0,"maxX":64,"maxZ":64})")},
                   {"terrain", object({})},
                   {"supportRecipe", text("AuthoredBindingsV2")},
                   {"resolverIdentity", raw(R"({"payloadVersion":1,"resolverVersion":2})")},
                   {"water", std::move(water)}});
}

} // namespace

std::string input(std::string_view kind, std::uint32_t index) {
    const bool valid = kind == "valid";
    const bool member = kind == "member";
    dice roll{next(seed + index)};
    auto document = root(roll, !valid);
    const auto edits = 1 + index % 3;
    for (std::uint32_t i = 0; member && i < edits; ++i)
        damage_member(document, roll, "water");
    auto bytes = serialize(document);
    for (std::uint32_t i = 0; !valid && !member && i < edits; ++i)
        damage_bytes(bytes, roll, static_cast<byte_damage>((index + i) % 5));
    return bytes;
}

} // namespace map_water_cases
