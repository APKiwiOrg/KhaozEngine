#include "map_page_rich.hpp"

#include "map_json_damage.hpp"

#include <algorithm>
#include <array>
#include <iterator>
#include <limits>

namespace map_page_trace {
namespace {

using namespace map_trace;
using field = std::pair<std::string_view, tree>;

constexpr std::array<std::string_view, 6> surfaces = {"s", "s1", "a.b", "\xc3\xa9", "\xee\x80\x80", "\xf0\x90\x80\x80"};
constexpr std::array<std::string_view, 8> names = {"a",  "b", "ab", "A", "\xc3\xa9", "\xee\x80\x80", "\xf0\x90\x80\x80",
                                                   "c d"};

std::string digest(dice& roll) {
    constexpr std::string_view digits = "0123456789abcdef";
    std::string result(64, '0');
    for (auto& digit : result)
        digit = digits[roll.below(16)];
    return result;
}

tree decimal(std::int64_t value) { return text(std::to_string(value)); }

tree integer(std::size_t value) { return number(static_cast<std::int64_t>(value)); }

/// An object whose members keep their order three times in four.
template <std::size_t count> tree shuffled(dice& roll, field (&&fields)[count]) {
    std::vector<field> entries(std::make_move_iterator(std::begin(fields)), std::make_move_iterator(std::end(fields)));
    if (roll.below(4) == 0)
        shuffle(roll, entries);
    return object(std::move(entries));
}

tree rect(dice& roll, khaoz::worlddata::map::surface_slot_rect value) {
    return shuffled(roll, {{"minX", number(value.min_x)},
                           {"minZ", number(value.min_z)},
                           {"maxXExclusive", number(value.max_x)},
                           {"maxZExclusive", number(value.max_z)}});
}

/// Some of the names, in any order, each once.
std::vector<std::string_view> some_names(dice& roll, std::size_t most) {
    std::vector<std::string_view> pool(names.begin(), names.end());
    shuffle(roll, pool);
    pool.resize(roll.below(most + 1));
    return pool;
}

tree texts(const std::vector<std::string_view>& values) {
    std::vector<tree> items;
    items.reserve(values.size());
    for (const auto value : values)
        items.push_back(text(value));
    return array(std::move(items));
}

tree key(dice& roll, std::string_view surface, std::int64_t x, std::int64_t z) {
    return shuffled(roll, {{"surfaceId", text(surface)}, {"slotX", decimal(x)}, {"slotZ", decimal(z)}});
}

page_case directory(dice& roll) {
    page_case result;
    result.surface = pick(roll, surfaces);
    constexpr auto lowest = std::numeric_limits<std::int64_t>::min();
    constexpr auto highest = std::numeric_limits<std::int64_t>::max();
    const auto corner = roll.below(8);
    const auto x = corner == 0 ? lowest : corner == 1 ? highest - 8 : static_cast<std::int64_t>(roll.below(9)) - 4;
    const auto z = static_cast<std::int64_t>(roll.below(9)) - 4;
    result.covers = {x, z, x + 8, z + 8};
    std::vector<std::size_t> spots(16);
    for (std::size_t i = 0; i < spots.size(); ++i)
        spots[i] = i;
    shuffle(roll, spots);
    const auto candidate = roll.below(8);
    spots.resize(1 + std::min(candidate, roll.below(8)));
    std::vector<tree> pages;
    for (const auto spot : spots) {
        const auto min_x = x + static_cast<std::int64_t>(spot % 4) * 2;
        const auto min_z = z + static_cast<std::int64_t>(spot / 4) * 2;
        const auto max_x = min_x + 1 + static_cast<std::int64_t>(roll.below(2));
        const auto max_z = min_z + 1 + static_cast<std::int64_t>(roll.below(2));
        auto covers = rect(roll, {min_x, min_z, max_x, max_z});
        auto sha = digest(roll);
        const auto count = 1 + roll.below(256);
        pages.push_back(
            shuffled(roll, {{"covers", std::move(covers)}, {"sha256", text(sha)}, {"entryCount", integer(count)}}));
    }
    result.entries = static_cast<std::int32_t>(pages.size());
    result.root = object({{"surfaceId", text(result.surface)},
                          {"covers", rect(roll, result.covers)},
                          {"pages", array(std::move(pages))}});
    return result;
}

tree cells(dice& roll, std::int64_t slot_x, std::int64_t slot_z) {
    const auto first_x = static_cast<std::int64_t>(roll.below(64));
    const auto first_z = static_cast<std::int64_t>(roll.below(64));
    const auto width = 1 + static_cast<std::int64_t>(roll.below(static_cast<std::size_t>(64 - first_x)));
    const auto depth = 1 + static_cast<std::int64_t>(roll.below(static_cast<std::size_t>(64 - first_z)));
    const auto min_x = slot_x * 64 + first_x;
    const auto min_z = slot_z * 64 + first_z;
    return rect(roll, {min_x, min_z, min_x + width, min_z + depth});
}

tree entry(dice& roll, std::string_view surface, std::int64_t x, std::int64_t z) {
    const auto extreme = roll.below(8) == 0;
    const auto low =
        extreme ? std::numeric_limits<std::int32_t>::min() : static_cast<std::int32_t>(roll.below(1000)) - 500;
    const auto high =
        extreme ? std::numeric_limits<std::int32_t>::max() : low + static_cast<std::int32_t>(roll.below(100));
    auto own = key(roll, surface, x, z);
    auto box = cells(roll, x, z);
    auto payload = digest(roll);
    auto semantic = digest(roll);
    std::vector<tree> dependencies;
    const auto dependency_count = roll.below(4);
    for (std::size_t i = 0; i < dependency_count; ++i) {
        const auto other = pick(roll, surfaces);
        const auto slot_z = static_cast<std::int64_t>(roll.below(3)) - 1;
        dependencies.push_back(key(roll, other, static_cast<std::int64_t>(i), slot_z));
    }
    auto records = some_names(roll, 4);
    std::vector<tree> incidents;
    for (const auto id : some_names(roll, 3)) {
        const auto other = pick(roll, surfaces);
        const auto slot_x = static_cast<std::int64_t>(roll.below(3)) - 1;
        const auto slot_z = static_cast<std::int64_t>(roll.below(3)) - 1;
        auto anchor = key(roll, other, slot_x, slot_z);
        incidents.push_back(shuffled(roll, {{"id", text(id)}, {"anchor", std::move(anchor)}}));
    }
    auto spaces = some_names(roll, 4);
    return shuffled(roll, {{"key", std::move(own)},
                           {"cells", std::move(box)},
                           {"minHeightUnits", number(low)},
                           {"maxHeightUnits", number(high)},
                           {"payloadSha256", text(payload)},
                           {"semanticSha256", text(semantic)},
                           {"dependencies", array(std::move(dependencies))},
                           {"recordIds", texts(records)},
                           {"incidentRecords", array(std::move(incidents))},
                           {"spaceIds", texts(spaces)}});
}

page_case index(dice& roll) {
    page_case result;
    result.surface = pick(roll, surfaces);
    const auto x = static_cast<std::int64_t>(roll.below(9)) - 4;
    const auto z = static_cast<std::int64_t>(roll.below(9)) - 4;
    const auto width = 1 + static_cast<std::int64_t>(roll.below(4));
    const auto depth = 1 + static_cast<std::int64_t>(roll.below(4));
    result.covers = {x, z, x + width, z + depth};
    // Slot keys in Z then X order, as a page stores them.
    std::vector<std::size_t> spots(static_cast<std::size_t>(width * depth));
    for (std::size_t i = 0; i < spots.size(); ++i)
        spots[i] = i;
    shuffle(roll, spots);
    const auto max_entries = std::min<std::size_t>(5, spots.size());
    const auto candidate = roll.below(max_entries);
    spots.resize(1 + std::min(candidate, roll.below(max_entries)));
    std::sort(spots.begin(), spots.end());
    std::vector<tree> entries;
    for (const auto spot : spots) {
        const auto slot_x = x + static_cast<std::int64_t>(spot) % width;
        const auto slot_z = z + static_cast<std::int64_t>(spot) / width;
        entries.push_back(entry(roll, result.surface, slot_x, slot_z));
    }
    result.entries = static_cast<std::int32_t>(entries.size());
    result.root = object({{"surfaceId", text(result.surface)},
                          {"covers", rect(roll, result.covers)},
                          {"entries", array(std::move(entries))}});
    return result;
}

} // namespace

page_case rich_page(std::uint32_t seed, bool is_directory, bool damaged) {
    dice roll{seed};
    auto result = is_directory ? directory(roll) : index(roll);
    std::vector<byte_damage> later;
    if (damaged) {
        const auto count = 1 + roll.below(3);
        for (std::size_t i = 0; i < count; ++i) {
            if (roll.below(2) == 0)
                damage_member(result.root, roll, is_directory ? "pages" : "entries");
            else
                later.push_back(static_cast<byte_damage>(roll.below(5)));
        }
    }
    result.bytes = serialize(result.root);
    for (const auto kind : later)
        damage_bytes(result.bytes, roll, kind);
    return result;
}

} // namespace map_page_trace
