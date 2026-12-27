#include "map_foliage_rich.hpp"

#include "worlddata/common/base64.hpp"
#include "worlddata/map/foliage.hpp"
#include "worlddata/map/root_surfaces.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace map_foliage_cases {
namespace {

using namespace map_trace;
using fields = std::vector<std::pair<std::string_view, tree>>;
using khaoz::worlddata::map::hex_text;
using khaoz::worlddata::map::foliage::coord;
using khaoz::worlddata::map::foliage::density;

constexpr std::array<std::string_view, 7> reals{
    "-0", "-0.0", "-0e-5", "0.25", "1e+1", "2.500E-1", "1.000000059604644775390625"};
constexpr std::array<std::string_view, 5> ids{"oak", "asset+", "\\uD800\\uDC00", "\\uE014", "branch"};
constexpr std::array<std::string_view, 4> owner_kinds{"Placement", "Surface", "Record", "Marker"};
constexpr std::array<std::string_view, 3> clearance_kinds{"Solid", "Door", "RoofAbove"};

template <typename Emit> tree list(std::size_t count, Emit emit) {
    std::vector<tree> rows;
    rows.reserve(count);
    for (std::size_t i = 0; i < count; ++i)
        rows.push_back(emit(i));
    return array(std::move(rows));
}

tree point(coord p) { return object({{"x", number(p.x)}, {"z", number(p.z)}}); }

tree binding(dice& roll) {
    const auto id = pick(roll, ids);
    if (roll.below(2) == 0)
        return object({{"surfaceId", text(id)}, {"kind", text("Surface")}});
    return object({{"searchBelow", number(1 + static_cast<std::int64_t>(roll.below(4)))},
                   {"spaceId", text(id)},
                   {"referenceY", raw(pick(roll, reals))},
                   {"searchAbove", number(static_cast<std::int64_t>(roll.below(4)))},
                   {"kind", text("Space")}});
}

tree owner(dice& roll, std::size_t index) {
    return object({{"scope", text("World")},
                   {"id", text("owner-" + std::to_string(index))},
                   {"kind", text(pick(roll, owner_kinds))}});
}

tree footprint(dice& roll) {
    const auto x = static_cast<std::int64_t>(roll.below(12));
    const auto z = static_cast<std::int64_t>(roll.below(12));
    return object({{"minX", number(x)}, {"minZ", number(z)}, {"maxX", number(x + 8)}, {"maxZ", number(z + 8)}});
}

tree models(dice& roll) {
    return list(1 + roll.below(3), [&](std::size_t index) {
        auto name = std::string(pick(roll, ids)).append(std::to_string(index));
        return object({{"assetId", text(name)}, {"weight", number(1 + static_cast<std::int64_t>(roll.below(20)))}});
    });
}

void materials(fields& row, dice& roll) {
    auto allowed = std::vector<tree>{};
    auto declared = std::vector<tree>{};
    for (std::size_t i = 0, count = roll.below(4); i < count; ++i) {
        const auto material = 1 + static_cast<std::int64_t>(i) * 72;
        declared.push_back(object({{"resourceId", text(pick(roll, ids))},
                                   {"kind", text(roll.below(2) == 0 ? "Water" : "Ordinary")},
                                   {"id", number(material)}}));
        if (roll.below(2) == 0)
            allowed.push_back(number(material));
    }
    shuffle(roll, declared);
    row.emplace_back("materials", array(std::move(declared)));
    row.emplace_back("allowedVisibleMaterials", array(std::move(allowed)));
}

tree rules(dice& roll) {
    return list(roll.below(4), [&](std::size_t index) {
        fields row{{"id", text("rule-" + std::to_string(index))},
                   {"kind", text(pick(roll, clearance_kinds))},
                   {"assetId", text(pick(roll, ids))},
                   {"footprint", footprint(roll)}};
        if (roll.below(2) == 0)
            row.emplace_back("placementTag", text(pick(roll, ids)));
        shuffle(roll, row);
        return object(std::move(row));
    });
}

tree masks(dice& roll) {
    return list(roll.below(3), [&](std::size_t index) {
        return object({{"id", text("mask-" + std::to_string(index))},
                       {"kind", text(pick(roll, clearance_kinds))},
                       {"support", binding(roll)},
                       {"footprint", footprint(roll)},
                       {"owner", owner(roll, index)}});
    });
}

tree supports(dice& roll) {
    return list(roll.below(3),
                [&](std::size_t index) { return object({{"support", binding(roll)}, {"owner", owner(roll, index)}}); });
}

tree ordinals(dice& roll) {
    return list(roll.below(4), [&](std::size_t index) {
        return object({{"surfaceId", text(std::string(pick(roll, ids)).append(std::to_string(index)))},
                       {"ordinal", number(static_cast<std::int64_t>(roll.below(8)))}});
    });
}

std::string pack_hash(std::size_t pack) { return std::string(64, static_cast<char>('a' + pack)); }

coord region(std::size_t pack) {
    constexpr std::array values{coord{1, 0}, coord{0, 0}, coord{2, -2}};
    return values[pack];
}

void add_pack(std::vector<tree>& packs, std::string_view id, std::size_t group, int size) {
    packs.push_back(object({{"layerId", text(id)},
                            {"region", point(region(group))},
                            {"payloadSha256", text(pack_hash(group))},
                            {"chunkCount", number(size)},
                            {"byteLength", number(12 + 1064 * std::int64_t{size})}}));
}

tree chunks(dice& roll, std::string_view id, std::vector<tree>* packs) {
    constexpr std::array keys{coord{1, 0}, coord{0, 1}, coord{1, 1}, coord{2, 1}, coord{0, 2}};
    const auto count = roll.below(keys.size() + 1);
    if (count == 0)
        return array({});
    const auto start = roll.below(keys.size() - count + 1);
    const auto groups = 1 + roll.below(std::min<std::size_t>(count, 3));
    std::array<int, 3> sizes{};
    std::vector<tree> rows;
    for (std::size_t i = 0; i < count; ++i) {
        const coord key = keys[start + i];
        const auto sample = static_cast<std::byte>(roll.below(256));
        density raw_density;
        raw_density.fill(sample);
        fields row{{"x", number(key.x)}, {"z", number(key.z)}};
        if (packs == nullptr) {
            row.emplace_back("density", text(khaoz::worlddata::encode_base64(raw_density)));
        } else {
            const auto group = i % groups;
            const auto owner_region = region(group);
            const auto members = 1 + roll.below(3);
            const auto chunk_digest = hex_text(khaoz::worlddata::sha256(raw_density));
            row.emplace_back("layerId", text(id));
            row.emplace_back("ownerRegion", point(owner_region));
            row.emplace_back("regions", list(members, [owner_region](std::size_t member) {
                                 return point({owner_region.x + static_cast<std::int32_t>(member), owner_region.z});
                             }));
            row.emplace_back("sha256", text(chunk_digest));
            row.emplace_back("packSha256", text(pack_hash(group)));
            row.emplace_back("dataOffset", number(52 + 1064 * std::int64_t{sizes[group]++}));
        }
        shuffle(roll, row);
        rows.push_back(object(std::move(row)));
    }
    if (packs != nullptr)
        for (std::size_t i = 0; i < groups; ++i)
            add_pack(*packs, id, i, sizes[i]);
    shuffle(roll, rows);
    return array(std::move(rows));
}

tree make_layer(dice& roll, std::size_t index, std::vector<tree>* packs) {
    const auto id = std::string(pick(roll, ids)).append(std::to_string(index));
    fields row{{"payloadVersion", number(1)},
               {"id", text(id)},
               {"support", binding(roll)},
               {"originX", raw(pick(roll, reals))},
               {"originZ", raw(pick(roll, reals))},
               {"cellSize", number(1 + static_cast<std::int64_t>(roll.below(8)))},
               {"width", number(96 + static_cast<std::int64_t>(roll.below(88)))},
               {"depth", number(96 + static_cast<std::int64_t>(roll.below(88)))},
               {"rowDirection", text("PositiveZ")},
               {"seed", number(std::bit_cast<std::int32_t>(roll.roll()))},
               {"spacing", number(1 + static_cast<std::int64_t>(roll.below(8)))},
               {"scaleMin", raw("5e-1")},
               {"scaleMax", number(1 + static_cast<std::int64_t>(roll.below(4)))},
               {"rootOffset", raw(pick(roll, reals))},
               {"models", models(roll)},
               {"policy", object({{"version", number(1)},
                                  {"id", text("legacy-tile")},
                                  {"normalBoundaryHeight", raw(pick(roll, reals))}})},
               {"excludeIndoors", raw(roll.below(2) == 0 ? "true" : "false")},
               {"excludeSolidObjects", raw(roll.below(2) == 0 ? "true" : "false")},
               {"doorClearance", number(static_cast<std::int64_t>(roll.below(5)))},
               {"edgeFade", number(static_cast<std::int64_t>(roll.below(5)))},
               {"compatibilityOrdinals", ordinals(roll)},
               {"clearanceRules", rules(roll)},
               {"exceptionMasks", masks(roll)},
               {"ownerSupports", supports(roll)},
               {"chunks", chunks(roll, id, packs)}};
    materials(row, roll);
    shuffle(roll, row);
    return object(std::move(row));
}

} // namespace

map_trace::tree rich(std::uint32_t seed, bool stored) {
    map_trace::dice roll{seed + 0xa738b6c1U};
    std::vector<map_trace::tree> packs;
    std::vector<map_trace::tree> layers;
    const auto count = seed % 16 == 0 ? 0 : 1 + roll.below(3);
    layers.reserve(count);
    for (std::size_t i = 0; i < count; ++i)
        layers.push_back(make_layer(roll, i, stored ? &packs : nullptr));
    map_trace::shuffle(roll, layers);
    fields root{{"payloadVersion", map_trace::number(1)}, {"layers", map_trace::array(std::move(layers))}};
    if (stored) {
        map_trace::shuffle(roll, packs);
        root.emplace_back("packs", map_trace::array(std::move(packs)));
    }
    map_trace::shuffle(roll, root);
    return map_trace::object(std::move(root));
}

} // namespace map_foliage_cases
