#include "map_tile_wide_cases.hpp"

#include "map_tile_cases.hpp"

#include <string_view>

namespace map_tile_cases {
namespace {

using khaoz::worlddata::map::map_tile_coord;
constexpr std::array<std::string_view, 4> keys{"placements", "spawns", "playerSpawns", "sculpt"};

void append_row(std::string& target, std::string_view row) {
    if (!target.empty() && !row.empty())
        target += ',';
    target.append(row);
}

std::string sculpt(map_tile_coord coord, unsigned seed, std::string_view first) {
    auto row = "{\"tileX\":" + std::to_string(coord.x) + ",\"tileZ\":" + std::to_string(coord.z) + ",\"deltas\":[";
    row.append(first);
    for (unsigned i = 1; i < 1024; ++i)
        row.append(i == seed % 29 + 1 ? ",1e-45" : ",0");
    return row.append("]}");
}

struct list_row {
    std::string_view list;
    std::string_view row;
};

void place_in_list(std::string& json, list_row added) {
    const auto [key, row] = added;
    const auto next = json.find("\"" + std::string(key) + "\":[") + key.size() + 4;
    if (json[next] != ']')
        json.insert(next, ",");
    json.insert(next, row);
}

std::string point(std::string_view id, int x, int z, std::string_view members) {
    return "{\"id\":\"" + std::string(id) + "\",\"x\":" + std::to_string(x) + ",\"z\":" + std::to_string(z) +
           std::string(members) + '}';
}

int ceil_sixteenths(int value) { return value < 0 ? value / 16 : (value + 15) / 16; }

} // namespace

wide_world wide(unsigned count, bool duplicate) {
    constexpr std::array<map_tile_coord, 12> coords{{
        {0, 0},
        {-1, -1},
        {0, -1},
        {-1, 0},
        {17, -16},
        {-17, 19},
        {12003, -13015},
        {-12003, 13015},
        {3, -15},
        {-16, 2},
        {15, 9},
        {16, 9},
    }};
    wide_world world{std::array{17, 31, 33}[count % 3], {}};
    for (unsigned i = 0; i < count; ++i) {
        const auto coord = coords[(i + count * 5) % coords.size()];
        const int x = coord.x * world.size;
        const int z = coord.z * world.size;
        auto& tile = world.tiles.emplace_back(wide_tile{coord, {}});
        const auto suffix = std::to_string(i);
        const auto id = duplicate && i < 2 ? "duplicate" : "place" + suffix;
        if (count != 12)
            append_row(tile.rows[0], point(id, x, z, R"(,"kind":"kit","y":1,"yaw":-0,"scale":1.25,"tags":["z","a"])"));
        if ((count + i) % 2 == 0) {
            const auto left = i % 2 == 0 ? R"(\uE000)" : R"(\uD800\uDC00)";
            const auto right = i % 2 == 0 ? R"(\uD800\uDC00)" : R"(\uE000)";
            append_row(tile.rows[1],
                       point(left + suffix, x + world.size - 1, z, R"(,"archetypeId":"npc","enabled":false)"));
            append_row(tile.rows[1], point(right + suffix, x, z + world.size - 1, R"(,"archetypeId":"npc")"));
        }
        if ((count + i) % 3 != 0)
            append_row(tile.rows[2], point("start" + suffix, x + 1, z + 1, R"(,"yaw":1e-45,"tags":["walk","z"])"));
        append_row(tile.rows[3], sculpt({ceil_sixteenths(x), ceil_sixteenths(z)}, count + i, "-0"));
    }
    return world;
}

std::string globals(int size) {
    return R"({"formatVersion":9,"id":"wide","tileSize":)" + std::to_string(size) +
           R"(,"bounds":{"minX":-500000,"minZ":-500000,"maxX":500000,"maxZ":500000},"playableBounds":{"minX":-500000,"minZ":-500000,"maxX":500000,"maxZ":500000},"resolverIdentity":{"payloadVersion":1,"resolverVersion":2},"supportRecipe":"AuthoredBindingsV2")";
}

std::string whole(const wide_world& world) {
    auto text = globals(world.size);
    std::array<std::string, 4> rows;
    for (const auto& tile : world.tiles) {
        for (std::size_t i = 0; i < rows.size(); ++i)
            append_row(rows[i], tile.rows[i]);
    }
    for (std::size_t i = 0; i < rows.size() - 1; ++i)
        text.append(",\"").append(keys[i]).append("\":[").append(rows[i]).append("]");
    return text.append(R"(,"terrainOverrides":{"cellSize":0.5,"tiles":[)").append(rows.back()).append("]}}");
}

std::string tile_text(const wide_tile& tile) {
    std::string text = R"({"$schema":"wide")";
    for (std::size_t i = 0; i < keys.size(); ++i)
        text.append(",\"").append(keys[i]).append("\":[").append(tile.rows[i]).append("]");
    return text.append("}");
}

std::string rich_tile(std::uint32_t seed) {
    auto text = input(false, "valid", seed);
    place_in_list(
        text,
        {"placements",
         R"({"id":"rich-p","kind":"rich-kind","x":0.25,"z":0.5,"y":-0.25,"yaw":4.25,"scale":1.25,"tags":["rich-p-tag","second"],"numericId":"9223372036854775807","assetId":"rich-asset","displayName":"rich-display","supportBinding":{"kind":"Surface","surfaceId":"rich-surface","spaceId":"rich-space","referenceY":0.75,"searchBelow":1.25,"searchAbove":1.75}})"});
    place_in_list(
        text, {"spawns",
               R"({"id":"rich-n","archetypeId":"rich-npc","x":1.25,"z":1.5,"tags":["rich-n-tag"],"enabled":false})"});
    place_in_list(
        text, {"playerSpawns", R"({"id":"rich-s","x":2.25,"z":2.5,"yaw":5.25,"tags":["rich-s-tag"],"enabled":false})"});
    place_in_list(text, {"sculpt", sculpt({1, 1}, seed, "0.25")});
    return text;
}

} // namespace map_tile_cases
