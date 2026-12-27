#include "map_patch_trace.hpp"

#include "worlddata/common/base64.hpp"

#include <algorithm>
#include <array>

namespace map_patch_tests {

using namespace map_trace;

namespace {

using strings = std::span<const std::string_view>;

// Small pools, so that each sort key decides between entries that are equal before it.
constexpr std::array<std::string_view, 4> surfaces = {"ground", "g", "g\xee\x80\x80", "g\xf0\x90\x80\x80"};
constexpr std::array<std::string_view, 5> slots = {"0", "1", "-1", "9223372036854775807", "-9223372036854775808"};
constexpr std::array<std::string_view, 8> coordinates = {
    "-3", "-1", "0", "1", "2", "6", "-9223372036854775808", "9223372036854775807"};
constexpr std::array<std::string_view, 4> denominators = {"1", "2", "3", "64"};
constexpr std::array<std::string_view, 4> anchors = {"a", "b", "\xee\x80\x80", "\xf0\x90\x80\x80"};
constexpr std::array<std::string_view, 12> names = {"a",
                                                    "b",
                                                    "ab",
                                                    "z",
                                                    "A",
                                                    "\xc3\xa9",
                                                    "\xee\x80\x80",
                                                    "\xf0\x90\x80\x80",
                                                    "\xef\xbf\xbf",
                                                    "q",
                                                    R"(<&>'\"\\\/)",
                                                    "\xed\x9f\xbf"};
constexpr std::array<std::string_view, 15> floats = {"-0.0", "0",    "1e-46",   "1e-45",    "3.4028235e38",
                                                     "0.1",  "1E2",  "-1.5e-7", "16777217", "123456789.125",
                                                     "1e15", "1e16", "1e-5",    "0.0001",   "8.5e-39"};

template <typename Make> tree list(dice& roll, std::size_t least, std::size_t most, Make make) {
    const auto count = least + roll.below(most - least + 1);
    std::vector<tree> items;
    items.reserve(count);
    for (std::size_t i = 0; i < count; ++i)
        items.push_back(make());
    return array(std::move(items));
}

template <typename Make> tree maybe(dice& roll, Make make) { return roll.below(5) < 3 ? make() : raw("null"); }

tree word(dice& roll, strings pool) { return text(pick(roll, pool)); }

tree key(dice& roll) {
    return object({{"surfaceId", word(roll, surfaces)}, {"slotX", word(roll, slots)}, {"slotZ", word(roll, slots)}});
}

tree address(dice& roll) {
    return object(
        {{"x", word(roll, coordinates)}, {"z", word(roll, coordinates)}, {"d", raw(pick(roll, denominators))}});
}

tree vertex(dice& roll) { return object({{"surfaceId", word(roll, surfaces)}, {"address", address(roll)}}); }

tree ref(dice& roll) { return object({{"id", word(roll, anchors)}, {"anchor", key(roll)}}); }

tree optional_ref(dice& roll) {
    return maybe(roll, [&] { return ref(roll); });
}

tree refs(dice& roll) {
    return list(roll, 0, 5, [&] { return ref(roll); });
}

tree boundaries(dice& roll) {
    return list(roll, 0, 5, [&] {
        return object({{"record", ref(roll)}, {"side", number(static_cast<std::int64_t>(roll.below(2)))}});
    });
}

tree edge(dice& roll) { return object({{"patch", key(roll)}, {"from", vertex(roll)}, {"to", vertex(roll)}}); }

tree slot_cells(dice& roll) {
    std::vector<std::int64_t> cells;
    const auto count = 1 + roll.below(4);
    std::int64_t cell = 0;
    for (std::size_t i = 0; i < count; ++i) {
        cell += static_cast<std::int64_t>(1 + roll.below(1023));
        cells.push_back(cell - 1);
    }
    std::vector<tree> items;
    items.reserve(cells.size());
    for (const auto value : cells)
        items.push_back(number(value));
    return array(std::move(items));
}

tree bound(dice& roll) {
    return object({{"kind", number(static_cast<std::int64_t>(roll.below(5)))},
                   {"surfaceId", maybe(roll, [&] { return word(roll, surfaces); })},
                   {"opening", optional_ref(roll)}});
}

tree unit(std::int64_t numerator, std::int64_t denominator) {
    return object({{"numerator", number(numerator)}, {"denominator", number(denominator)}});
}

tree water(dice& roll) {
    constexpr std::array<std::string_view, 2> rows = {"PositiveZ", "NegativeZ"};
    const auto numerator = roll.below(2) == 0 ? 1 : 3;
    const auto denominator = 1 + static_cast<std::int64_t>(roll.below(2));
    return object({{"frame", object({{"cellUnitMetres", unit(numerator, denominator)},
                                     {"heightUnitMetres", unit(1, 100)},
                                     {"rowDirection", word(roll, rows)},
                                     {"datum", text("WorldY0")}})},
                   {"rects", list(roll, 0, 2,
                                  [&] {
                                      return object({{"minX", word(roll, slots)},
                                                     {"minZ", text("0")},
                                                     {"maxX", text("1")},
                                                     {"maxZ", word(roll, slots)}});
                                  })},
                   {"rings", list(roll, 0, 2, [&] {
                        return object({{"vertices", list(roll, 0, 3, [&] { return address(roll); })}});
                    })}});
}

using members = std::vector<std::pair<std::string_view, tree>>;

members seam(dice& roll) {
    return {{"first", edge(roll)},
            {"second", edge(roll)},
            {"pairs", list(roll, 0, 6, [&] { return object({{"first", vertex(roll)}, {"second", vertex(roll)}}); })}};
}

members chain(dice& roll) {
    constexpr std::array<std::string_view, 3> heights = {"0", "-2147483648", "2147483647"};
    return {{"kind", number(static_cast<std::int64_t>(roll.below(2)))},
            {"sourcePatch", maybe(roll, [&] { return key(roll); })},
            {"vertices", list(roll, 2, 5, [&] {
                 return object({{"vertex", vertex(roll)},
                                {"heightUnits", maybe(roll, [&] { return raw(pick(roll, heights)); })}});
             })}};
}

members space(dice& roll) {
    return {{"kind", number(static_cast<std::int64_t>(roll.below(3)))},
            {"parent", optional_ref(roll)},
            {"aliasOf", optional_ref(roll)},
            {"domainTags", list(roll, 0, 4, [&] { return word(roll, names); })},
            {"walls", boundaries(roll)},
            {"portals", boundaries(roll)},
            {"links", refs(roll)}};
}

members prism(dice& roll) {
    return {{"payloadVersion", number(1)},
            {"space", ref(roll)},
            {"parent", ref(roll)},
            {"instanceId", maybe(roll, [&] { return word(roll, names); })},
            {"storeyId", word(roll, names)},
            {"footprint", water(roll)},
            {"lowerY", raw(pick(roll, floats))},
            {"upperY", raw(pick(roll, floats))}};
}

members record_members(dice& roll, std::string_view type) {
    if (type == "seam")
        return seam(roll);
    if (type == "chain")
        return chain(roll);
    if (type == "strip")
        return {{"lowerChain", ref(roll)},
                {"upperChain", ref(roll)},
                {"facing", number(static_cast<std::int64_t>(roll.below(3)))},
                {"materialId", number(static_cast<std::int64_t>(roll.below(2) == 0 ? 0 : 65535))}};
    if (type == "portal")
        return {{"fromSpace", ref(roll)},
                {"toSpace", ref(roll)},
                {"interval", list(roll, 0, 5, [&] { return vertex(roll); })},
                {"bandBottom", ref(roll)},
                {"bandTop", optional_ref(roll)}};
    if (type == "opening")
        return {{"patch", key(roll)}, {"slotCells", slot_cells(roll)}};
    if (type == "link")
        return {{"upperSpace", ref(roll)},
                {"lowerSpace", ref(roll)},
                {"openings", refs(roll)},
                {"portals", refs(roll)},
                {"geometryOwners", refs(roll)}};
    if (type == "space")
        return space(roll);
    if (type == "prism")
        return prism(roll);
    return {{"space", ref(roll)},
            {"lattice", key(roll)},
            {"slotCells", slot_cells(roll)},
            {"lower", bound(roll)},
            {"upper", bound(roll)}};
}

tree record(dice& roll, std::string_view id) {
    constexpr std::array<std::string_view, 9> types = {"seam", "chain", "strip", "portal",   "opening",
                                                       "link", "space", "prism", "footprint"};
    const auto type = pick(roll, types);
    members result = {{"type", text(type)}, {"id", text(id)}};
    for (auto& entry : record_members(roll, type))
        result.push_back(std::move(entry));
    return object(std::move(result));
}

std::string base64(std::span<const std::byte> bytes) {
    std::string result = "\"";
    khaoz::worlddata::append_base64(result, bytes);
    return result += '"';
}

struct grid {
    std::size_t width;
    std::size_t depth;
    std::vector<bool> present;

    [[nodiscard]] bool at(std::size_t x, std::size_t z) const { return present[z * width + x]; }
};

template <typename T> std::vector<T> some(dice& roll, std::vector<T> values) {
    shuffle(roll, values);
    values.resize(roll.below(std::min<std::size_t>(6, values.size()) + 1));
    return values;
}

tree dependencies(dice& roll, const grid& cells) {
    std::vector<std::pair<std::size_t, std::size_t>> corners;
    for (std::size_t x = 0; x <= cells.width; ++x) {
        for (std::size_t z = 0; z <= cells.depth; ++z)
            corners.emplace_back(x, z);
    }
    std::vector<tree> items;
    for (const auto& [x, z] : some(roll, std::move(corners))) {
        items.push_back(object({{"cornerX", number(static_cast<std::int64_t>(x))},
                                {"cornerZ", number(static_cast<std::int64_t>(z))},
                                {"owner", object({{"patch", key(roll)}, {"address", address(roll)}})}}));
    }
    return array(std::move(items));
}

struct side {
    std::size_t x;
    std::size_t z;
    unsigned edge;
};

std::vector<side> outer_sides(const grid& cells) {
    std::vector<side> sides;
    for (std::size_t x = 0; x < cells.width; ++x) {
        for (std::size_t z = 0; z < cells.depth; ++z) {
            if (!cells.at(x, z))
                continue;
            const bool open[4] = {z == 0 || !cells.at(x, z - 1), x + 1 == cells.width || !cells.at(x + 1, z),
                                  z + 1 == cells.depth || !cells.at(x, z + 1), x == 0 || !cells.at(x - 1, z)};
            for (unsigned edge = 0; edge < 4; ++edge) {
                if (open[edge])
                    sides.push_back({x, z, edge});
            }
        }
    }
    return sides;
}

tree subdivisions(dice& roll, const grid& cells) {
    std::vector<tree> items;
    for (const auto& item : some(roll, outer_sides(cells))) {
        items.push_back(object({{"cellX", number(static_cast<std::int64_t>(item.x))},
                                {"cellZ", number(static_cast<std::int64_t>(item.z))},
                                {"edge", number(item.edge)},
                                {"segments", number(2 + static_cast<std::int64_t>(roll.below(63)))}}));
    }
    return array(std::move(items));
}

std::byte low(std::size_t value) { return static_cast<std::byte>(value); }

tree rich_patch(dice& roll) {
    const bool strip = roll.below(8) == 0;
    const auto width = strip ? 64 : 1 + roll.below(6);
    const auto depth = strip ? 1 : 1 + roll.below(6);
    const auto min_x = roll.below(65 - width);
    const auto min_z = roll.below(65 - depth);
    std::vector<std::byte> heights((width + 1) * (depth + 1) * 4);
    for (auto& byte : heights)
        byte = low(roll.below(256));
    std::vector<std::byte> cells(width * depth * 8);
    for (std::size_t i = 0; i < cells.size(); i += 8) {
        for (std::size_t j = 0; j < 4; ++j)
            cells[i + j] = low(roll.below(256));
        cells[i + 4] = low(roll.below(4));
        cells[i + 5] = low(roll.below(4));
        cells[i + 6] = low(roll.below(32));
        cells[i + 7] = low(roll.below(3));
    }
    grid shape{width, depth, {}};
    std::vector<std::byte> presence((width * depth + 63) / 64 * 8);
    for (std::size_t i = 0; i < width * depth; ++i) {
        shape.present.push_back(roll.below(2) == 0);
        if (shape.present.back())
            presence[i / 8] |= low(std::size_t{1} << (i % 8));
    }
    auto corner_dependencies = dependencies(roll, shape);
    auto edge_subdivisions = subdivisions(roll, shape);
    std::vector<std::string_view> ids(names.begin(), names.end());
    shuffle(roll, ids);
    ids.resize(roll.below(6));
    std::vector<tree> records;
    records.reserve(ids.size());
    for (const auto id : ids)
        records.push_back(record(roll, id));
    return object({{"key", object({{"surfaceId", text("ground")}, {"slotX", text("0")}, {"slotZ", text("0")}})},
                   {"cellMinX", number(static_cast<std::int64_t>(min_x))},
                   {"cellMinZ", number(static_cast<std::int64_t>(min_z))},
                   {"width", number(static_cast<std::int64_t>(width))},
                   {"depth", number(static_cast<std::int64_t>(depth))},
                   {"heights", raw(base64(heights))},
                   {"cells", raw(base64(cells))},
                   {"presence", raw(base64(presence))},
                   {"cornerDependencies", std::move(corner_dependencies)},
                   {"edgeSubdivisions", std::move(edge_subdivisions)},
                   {"records", array(std::move(records))}});
}

} // namespace

std::string rich(std::uint32_t seed) {
    dice roll{seed};
    return serialize(rich_patch(roll));
}

std::string damaged_members(std::uint32_t seed) {
    dice roll{seed};
    auto patch = rich_patch(roll);
    const auto count = 1 + roll.below(3);
    for (std::size_t i = 0; i < count; ++i)
        damage_member(patch, roll, "records");
    return serialize(patch);
}

std::string damaged_bytes(byte_damage kind, std::uint32_t seed) {
    dice roll{seed};
    auto bytes = serialize(rich_patch(roll));
    const auto count = 1 + roll.below(3);
    for (std::size_t i = 0; i < count; ++i)
        damage_bytes(bytes, roll, kind);
    return bytes;
}

} // namespace map_patch_tests
