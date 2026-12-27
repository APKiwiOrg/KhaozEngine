#include "map_foliage_cases.hpp"

#include "worlddata/common/base64.hpp"
#include "worlddata/common/sha256.hpp"
#include "worlddata/map/foliage.hpp"
#include "worlddata/map/root_surfaces.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <fstream>
#include <stdexcept>
#include <utility>

namespace map_foliage_cases {
namespace {

using khaoz::worlddata::encode_base64;
using khaoz::worlddata::sha256;
using khaoz::worlddata::map::hex_text;
using khaoz::worlddata::map::foliage::density;

std::uint32_t next(std::uint32_t& state) {
    state ^= state << 13U;
    state ^= state >> 17U;
    state ^= state << 5U;
    return state;
}

void replace(std::string& text, std::string_view from, std::string_view to, bool all = true) {
    auto index = text.find(from);
    if (index == std::string::npos && !all)
        throw std::runtime_error("foliage recipe needle not found: " + std::string(from));
    while (index != std::string::npos) {
        text.replace(index, from.size(), to);
        if (!all)
            return;
        index = text.find(from, index + to.size());
    }
}

void append(std::string& array, std::string_view value) {
    if (array.size() > 1)
        array.push_back(',');
    array.append(value);
}

std::string repetitions(std::string_view value, std::size_t count) {
    std::string list("[");
    for (std::size_t index = 0; index < count; ++index)
        append(list, value);
    return list + "]";
}

struct list_edit {
    std::string_view name;
    std::string_view replacement;
};

void replace_list(std::string& text, list_edit edit) {
    const auto key = "\"" + std::string(edit.name) + "\":[";
    const auto found = text.find(key);
    if (found == std::string::npos)
        throw std::runtime_error("foliage list not found: " + std::string(edit.name));
    const auto start = found + key.size() - 1;
    std::size_t depth = 0;
    for (auto end = start; end < text.size(); ++end) {
        if (text[end] == '[')
            ++depth;
        if (text[end] == ']' && --depth == 0) {
            text.replace(start, end - start + 1, edit.replacement);
            return;
        }
    }
    throw std::runtime_error("foliage recipe has an incomplete list");
}

struct position {
    int x;
    int z;
    int pack;
    int offset;
};
constexpr std::array positions{position{1, 1, 0, 2180}, position{0, 0, 0, 52}, position{2, 2, 1, 52},
                               position{0, 1, 0, 1116}, position{2, 0, 2, 52}};

std::string chunks(std::string_view layer, std::size_t shift, bool stored) {
    std::string rows("[");
    for (std::size_t index = 0; index < positions.size(); ++index) {
        const auto at = (index + shift) % positions.size();
        const auto [x, z, pack, offset] = positions[at];
        const auto coordinates = R"("x":)" + std::to_string(x) + R"(,"z":)" + std::to_string(z);
        if (!stored) {
            append(rows, "{" + coordinates + R"(,"density":"@D)" + std::to_string(at) + "@\"}");
            continue;
        }
        constexpr std::array regions{R"({"x":0,"z":0})", R"({"x":2,"z":-2})", R"({"x":1,"z":0})"};
        const std::string region = regions[static_cast<std::size_t>(pack)];
        const auto memberships = pack == 0 ? region + R"(,{"x":1,"z":0})" : region;
        std::string row(R"({"layerId":")");
        row.append(layer).append("\",").append(coordinates).append(R"(,"ownerRegion":)").append(region);
        row.append(R"(,"regions":[)").append(memberships).append(R"(],"sha256":"@H)").append(std::to_string(at));
        row.append(R"(@","packSha256":"@PACK)").append(std::to_string(pack));
        row.append(R"(@","dataOffset":)").append(std::to_string(offset)).push_back('}');
        append(rows, row);
    }
    return rows + "]";
}

void packs(std::string& rows, std::string_view id, std::size_t shift) {
    const auto head = R"({"layerId":")" + std::string(id);
    const std::array packs{
        head + R"(","region":{"x":0,"z":0},"payloadSha256":"@PACK0@","chunkCount":3,"byteLength":3204})",
        head + R"(","region":{"x":2,"z":-2},"payloadSha256":"@PACK1@","chunkCount":1,"byteLength":1076})",
        head + R"(","region":{"x":1,"z":0},"payloadSha256":"@PACK2@","chunkCount":1,"byteLength":1076})"};
    for (std::size_t index = 0; index < packs.size(); ++index)
        append(rows, packs[(index + shift) % packs.size()]);
}

std::string repeated_token(std::string_view token, std::size_t count) {
    std::string result;
    for (std::size_t index = 0; index < count; ++index)
        result.append(token);
    return result;
}

} // namespace

corpus load() {
    std::ifstream file("fixtures/map/foliage-recipes.tsv", std::ios::binary);
    if (!file)
        throw std::runtime_error("missing foliage recipes");
    corpus result;
    std::string line;
    std::getline(file, line);
    while (std::getline(file, line)) {
        if (line.ends_with('\r'))
            line.pop_back();
        std::vector<std::string> cells;
        for (std::size_t start = 0;;) {
            const auto end = line.find('\t', start);
            cells.push_back(line.substr(start, end - start));
            if (end == std::string::npos)
                break;
            start = end + 1;
        }
        if (cells[1] == "template") {
            (cells[0] == "layer" ? result.layer : result.model) = std::move(cells[3]);
            continue;
        }
        result.recipes.push_back(
            {cells[0], cells[1], static_cast<std::uint32_t>(std::stoul(cells[2])), {cells.begin() + 3, cells.end()}});
    }
    return result;
}

std::string make(const corpus& input, const recipe& row, std::uint32_t seed, bool stored) {
    auto state = seed + 0x1b873593U;
    const auto random_seed = std::bit_cast<std::int32_t>(next(state));
    const auto weight = std::to_string(next(state) % 31 + 1);
    const auto shift = next(state) % positions.size();
    const auto pack_shift = next(state) % 3;
    const bool extras =
        next(state) % 3 != 0 || row.name == "semantic-layer-duplicate" || row.name.starts_with("preflight-");
    std::array<std::string, positions.size()> encodings;
    std::array<std::string, positions.size()> hashes;
    for (std::size_t index = 0; index < encodings.size(); ++index) {
        density raw{};
        for (auto& value : raw)
            value = static_cast<std::byte>(next(state) & 255U);
        encodings[index] = encode_base64(raw);
        hashes[index] = hex_text(sha256(raw));
    }
    constexpr std::array<std::string_view, 3> layer_tokens{"@L0@", "@L1@", "@L2@"};
    std::string layer_list("[");
    std::string pack_list("[");
    for (std::size_t index = 0; index < (extras ? layer_tokens.size() : 1); ++index) {
        const auto id = layer_tokens[index];
        auto text = input.layer;
        replace(text, "@LAYER@", id);
        replace(text, "@CHUNKS@", row.name == "empty-optionals" ? "[]" : chunks(id, shift, stored));
        if (row.name == "empty-optionals") {
            for (auto list : {"ownerSupports", "exceptionMasks", "clearanceRules", "compatibilityOrdinals"})
                replace_list(text, {.name = list, .replacement = "[]"});
        }
        if (row.name == "boundary-models" || row.name == "limit-models")
            replace(text, R"([{"assetId":"model-b","weight":2.5e0},{"assetId":"model-a","weight":@WEIGHT@}])",
                    repetitions(input.model, row.name == "boundary-models" ? 256U : 257U));
        append(layer_list, text);
        if (stored && row.name != "empty-optionals")
            packs(pack_list, id, pack_shift);
    }
    if (row.name == "empty-set") {
        layer_list = "[";
        pack_list = "[";
    }
    layer_list += ']';
    pack_list += ']';
    std::string result = R"({"payloadVersion":1,"layers":)" + layer_list;
    if (stored)
        result += R"(,"packs":)" + pack_list;
    result += '}';
    if (row.name == "null-section")
        return "null";
    if (row.name == "scalar-section")
        return "0";
    if (row.name == "wrong-layers")
        return stored ? R"({"payloadVersion":1,"layers":{},"packs":[]})" : R"({"payloadVersion":1,"layers":{}})";
    if (row.name.starts_with("capacity-document-chunks")) {
        std::string layers("[");
        auto heavy = input.layer;
        replace(heavy, "@CHUNKS@", repetitions("0", 16'384));
        replace(heavy, "@LAYER@", "@L0@");
        for (std::size_t index = 0; index < 4; ++index)
            append(layers, heavy);
        if (row.name == "capacity-document-chunks") {
            replace_list(heavy, {.name = "chunks", .replacement = "[0]"});
            append(layers, heavy);
        }
        layers += ']';
        replace_list(result, {.name = "layers", .replacement = layers});
    } else if (row.name == "semantic-layer-duplicate") {
        replace(result, "@L1@", "@L0@");
    } else if (row.name == "semantic-layer-empty") {
        replace(result, "@L0@", "");
    } else if (row.name == "stored-missing-packs") {
        result.resize(result.rfind(R"(,"packs":)"));
        result += '}';
    } else if (row.name.starts_with("section-limit")) {
        return R"({ "payloadVersion": /* compact copy omits trivia */ 1, "layers": [] })";
    } else if (row.edits.size() == 3 && row.edits[0] == "@COUNT@") {
        replace_list(result, {.name = row.edits[1], .replacement = repetitions("0", std::stoul(row.edits[2]))});
        if (row.name == "preflight-count-before-next-layer")
            replace(result, R"("id":"@L1@","payloadVersion":1)", R"("id":"@L1@","payloadVersion":2)", false);
    } else {
        for (std::size_t index = 0; index + 1 < row.edits.size(); index += 2)
            replace(result, row.edits[index], row.edits[index + 1] == "@DELETE@" ? "" : row.edits[index + 1], false);
    }

    replace(result, "@SUPPORT@",
            (seed & 1U) == 0
                ? R"({"kind":"Surface","surfaceId":"ground"})"
                : R"({"kind":"Space","spaceId":"space","referenceY":-0.0,"searchBelow":2,"searchAbove":3})");
    replace(result, "@SEED@", std::to_string(random_seed));
    replace(result, "@WEIGHT@", weight);
    replace(result, "@L0@", "layer");
    replace(result, "@L1@", "\\uE000");
    replace(result, "@L2@", "\\uD800\\uDC00");
    for (std::size_t index = 0; index < encodings.size(); ++index) {
        const auto number = std::to_string(index);
        replace(result, "@D" + number + "@", encodings[index]);
        replace(result, "@H" + number + "@", hashes[index]);
    }
    replace(result, "@PACK0@", std::string(64, 'a'));
    replace(result, "@PACK1@", std::string(64, 'b'));
    replace(result, "@PACK2@", std::string(64, 'c'));
    if (row.name == "bad-density-canonical") {
        constexpr std::string_view base64 = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
        auto noncanonical = encodings[0];
        auto& last = noncanonical[noncanonical.size() - 3];
        last = base64[base64.find(last) + 1];
        replace(result, "@NONCANON@", noncanonical);
    }
    if (row.name == "density-utf16-limit")
        replace(result, "@UTF16_LIMIT@", repeated_token("\\uD800\\uDC00", 683) + "AAA");
    if (row.name == "density-raw-limit")
        replace(result, "@RAW_LIMIT@", repeated_token("\\u002B", 1369));
    if (row.name == "density-token-bytes-exact")
        replace(result, "@RAW_EXACT@", repeated_token("\\u002B", 1368));
    if (row.name == "density-characters-exact")
        replace(result, "@CHARS_EXACT@", std::string(1368, 'A'));
    if (row.name == "density-escaped-ascii-over")
        replace(result, "@ESCAPED_ASCII@", repeated_token("\\u0041", 1369));
    if (row.name == "number-long")
        replace(result, "@LONG_EXACT@", "1" + std::string(20'000, '0') + "1e-20001");
    if (row.name == "number-long-overflow")
        replace(result, "@LONG_OVERFLOW@", std::string(20'000, '9'));
    if (row.name == "byte-utf8")
        replace(result, "@BADUTF8@", "\xc0\xaf");
    if (row.name == "cut")
        result.resize(result.size() - 1 - seed);
    if (row.name == "second-value")
        result += " 0";
    return result;
}

std::string whole_root(std::string_view foliage, bool stored) {
    constexpr std::string_view head =
        R"({"formatVersion":9,"id":"fixture","bounds":{"minX":0,"minZ":0,"maxX":512,"maxZ":512},"terrain":{},)";
    return std::string(head) + (stored ? R"("schemeVersion":1,"tiles":[],)" : "") + R"("foliage":)" +
           std::string(foliage) + '}';
}

} // namespace map_foliage_cases
