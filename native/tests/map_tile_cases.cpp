#include "map_tile_cases.hpp"

#include <array>
#include <cstddef>
#include <utility>

namespace map_tile_cases {
namespace {

std::uint32_t next(std::uint32_t& state) {
    state ^= state << 13U;
    state ^= state >> 17U;
    state ^= state << 5U;
    return state;
}

} // namespace

std::string input(bool document, std::string_view group, std::uint32_t index) {
    auto seed = (index + 1U) * 0x9e3779b9U;
    constexpr std::array<std::string_view, 5> numbers{"-0", "1e-45", "16.999998", "8.75e-1", "3"};
    constexpr std::array<std::string_view, 5> identities{"z", "a", R"(\uE000)", R"(\uD800\uDC00)", "b"};
    const bool damage = group != "valid";
    std::string text =
        document
            ? R"({"formatVersion":9,"id":"trace","tileSize":17,"bounds":{"minX":-100,"minZ":-100,"maxX":100,"maxZ":100},"playableBounds":{"minX":-100,"minZ":-100,"maxX":100,"maxZ":100},"resolverIdentity":{"payloadVersion":1,"resolverVersion":2},"supportRecipe":"AuthoredBindingsV2","numericIdHighWaterMark":"9223372036854775807")"
            : R"({"$schema":"annotation")";
    constexpr std::array<std::string_view, 3> names{"placements", "spawns", "playerSpawns"};
    for (std::size_t list = 0; list < names.size(); ++list) {
        text.append(",\"").append(names[list]).append("\":[");
        auto count = next(seed) % 5U;
        if (damage)
            ++count;
        const auto first = next(seed) % identities.size();
        for (std::size_t row = 0; row < count; ++row) {
            if (row != 0)
                text += ',';
            text.append(R"({"id":")").append(identities[(row + first) % identities.size()]).append(R"(","x":)");
            text.append(numbers[next(seed) % numbers.size()])
                .append(R"(,"z":)")
                .append(numbers[next(seed) % numbers.size()]);
            if (list == 0) {
                text.append(R"(,"kind":"kit","scale":)").append(numbers[2U + next(seed) % 3U]);
                if (next(seed) % 2U == 0)
                    text.append(R"(,"y":null,"displayName":"display","numericId":")")
                        .append(row == 0 ? "9223372036854775807" : std::to_string(row))
                        .append("\"");
                if (!document && next(seed) % 2U == 0)
                    text.append(
                        R"(,"supportBinding":{"kind":"Space","spaceId":"hall","referenceY":2,"searchAbove":0.5})");
            } else {
                text.append(R"(,"enabled":)").append(next(seed) % 2U == 0 ? "false" : "true");
                if (list == 1)
                    text.append(R"(,"archetypeId":"npc")");
                else
                    text.append(R"(,"yaw":)").append(numbers[next(seed) % numbers.size()]);
            }
            text.append(next(seed) % 2U == 0 ? R"(,"tags":["tagAlpha","b","\u00e9"]})" : R"(,"tags":["tagAlpha"]})");
        }
        text += ']';
    }

    text.append(document ? R"(,"terrainOverrides":{"cellSize":0.5,"tiles":[)" : R"(,"sculpt":[)");
    if (next(seed) % 8U == 0 || (group == "member" && index % 17U == 0)) {
        text.append(R"({"tileX":0,"tileZ":0,"deltas":[)").append(numbers[next(seed) % numbers.size()]);
        for (std::uint32_t i = 1; i < 1024; ++i)
            text.append(i == index % 31U ? ",1e-45" : ",0");
        text.append("]}");
    }
    text.append(document ? "]}}" : "]}");

    if (group == "member") {
        constexpr std::array<std::pair<std::string_view, std::string_view>, 7> changes{{
            {R"("kind":"kit")", R"("kind":"kit","KiNd":"kit")"},
            {R"("archetypeId":"npc")", R"("archetypeId":false)"},
            {R"("tags":[)", R"("extraTags":[)"},
            {R"("kind":"kit")", R"("numericId":false,"kind":"kit")"},
            {R"("tileX":0)", R"("tileX":"0")"},
            {R"("yaw":)", R"("badYaw":)"},
            {R"("enabled":true)", R"("enabled":"true")"},
        }};
        const auto start = next(seed) % changes.size();
        const auto count = 1U + next(seed) % 3U;
        std::size_t applied = 0;
        for (std::size_t i = 0; i < changes.size() && applied < count; ++i) {
            const auto& [from, to] = changes[(start + i) % changes.size()];
            const auto at = text.find(from);
            if (at != std::string::npos) {
                text.replace(at, from.size(), to);
                ++applied;
            }
        }
    } else if (group == "byte") {
        constexpr std::string_view tag = "tagAlpha";
        std::size_t at = text.find(tag);
        const auto count = 1U + next(seed) % 3U;
        for (std::uint32_t i = 0; i < count && at != std::string::npos; ++i) {
            const auto offset = next(seed) % tag.size();
            text[at + offset] = index % 2U == 0 ? static_cast<char>(0xff) : '\t';
            at = text.find(tag, at + tag.size());
        }
    }
    return text;
}

} // namespace map_tile_cases
