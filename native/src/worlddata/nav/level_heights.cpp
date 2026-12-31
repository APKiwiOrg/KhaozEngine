#include "level_heights.hpp"
#include "stand_joins.hpp"

#include <algorithm>
#include <cmath>
#include <limits>

namespace khaoz::worlddata::nav {
namespace {

/// Between which heights a body rests, twice the same one when that is known.
struct height_range {
    float low, high;
};

/// The least and the most between a height and something in a range.
struct distance_range {
    float least, most;
};

distance_range distance(height_range range, float height) noexcept {
    const float low = std::abs(range.low - height);
    const float high = std::abs(range.high - height);
    return {range.low <= height && range.high >= height ? 0.0F : std::min(low, high), std::max(low, high)};
}

enum class answer : uint8_t { no, yes, unclear };

/// What lies in the column of the feet.
struct feet_column {
    const block_body* body{};
    const surface_columns* read{};
    direction in_block{};
    float feet{};
};

bool is_open(const feet_column& at) noexcept {
    return at.read->column(at.in_block.x, at.in_block.z).count == 1 &&
           at.body->columns().column(at.in_block.x, at.in_block.z).count == 1;
}

/// Compares the feet with a level and all else in their column. It is only unclear while a height is a range.
template <class Heights>
answer compare(const feet_column& at, level_height level, height_range at_feet, float room, Heights heights) noexcept {
    const auto own = distance(at_feet, at.feet);
    if (at_feet.low - at.feet >= room)
        return answer::no;
    bool clear = at_feet.high - at.feet < room;
    if (!at.body)
        return clear ? answer::yes : answer::unclear;
    // Without a stand of its own a level gives way to one that lies no farther away, rounding included.
    const float clearly = level.stand ? 0.0F : 0.001F;
    const auto [first, count] = at.body->columns().column(at.in_block.x, at.in_block.z);
    uint8_t rank = 0;
    for (uint32_t surface = first; surface < first + count; ++surface) {
        if (!at.body->stands(surface))
            continue;
        const auto place = rank++;
        if (level.stand && level.stand->surface == surface)
            continue;
        const height_range stand = heights(place, surface);
        const auto other = distance(stand, at.feet);
        if (other.most < own.least)
            return answer::no;
        if (other.least > own.most + clearly)
            continue;
        if (other.least != other.most || own.least != own.most)
            clear = false;
        // Of two at the same distance the lower one counts. Two stands can rest at one height.
        else if (!level.stand || stand.low < at_feet.low)
            return answer::no;
    }
    const auto [lowest, floors] = at.read->column(at.in_block.x, at.in_block.z);
    for (uint32_t surface = lowest; surface < lowest + floors; ++surface) {
        const float floor = at.read->height(surface);
        const float away = std::abs(floor - at.feet);
        if (away >= own.most)
            continue;
        const auto between = distance(at_feet, floor);
        const bool from_middle = std::abs(level.in_middle - floor) >= room;
        if (!from_middle && between.most < room)
            continue;
        if (away < own.least && (from_middle || between.least >= room))
            return answer::no;
        clear = false;
    }
    return clear ? answer::yes : answer::unclear;
}

} // namespace

bool feet_at_level(level_columns& columns, std::optional<direction> column, khaoz_nav_vector feet,
                   level_height level) noexcept {
    const auto [step, room] = columns.size();
    if (!level.stand && !(std::abs(level.in_middle - feet.y) <= step))
        return false;
    feet_column at{.feet = feet.y};
    if (column) {
        at.body = columns.at(*column);
        at.read = columns.read();
        at.in_block = {in_block_of(column->x), in_block_of(column->z)};
    }
    const auto stored = [&](uint32_t surface) -> height_range {
        const float middle = at.body->resting(surface);
        const float spread = at.body->spread(surface, at.in_block);
        return {middle - spread, middle + spread};
    };
    const height_range last{level.in_middle, level.in_middle};
    const auto at_feet = level.stand ? stored(level.stand->surface) : last;
    // On open ground nothing else lies in the column, so only the room under the level counts.
    if (level.stand && is_open(at) && at_feet.high - feet.y < room)
        return true;
    const auto first = compare(at, level, at_feet, room, [&](uint8_t, uint32_t surface) { return stored(surface); });
    if (first != answer::unclear || !column)
        return first == answer::yes;

    const auto centre = columns.world().centers().at(column->x, column->z);
    const auto cell_size = columns.world().centers().cell_size;
    const offset_from_centre x(feet.x, centre.x, cell_size), z(feet.z, centre.z, cell_size);
    auto around = columns;
    around.ask_again();
    const stand_joins joins(around);
    const auto rests = [&](uint8_t rank) -> height_range {
        const float height = joins.height_at({rank, column->x, column->z}, x, z);
        return {height, height};
    };
    const auto exact = compare(at, level, level.stand ? rests(level.stand->rank) : last, room,
                               [&](uint8_t rank, uint32_t) { return rests(rank); });
    if (const auto place = around.lacking()) {
        columns.lack(*place);
        return false;
    }
    return exact == answer::yes;
}

} // namespace khaoz::worlddata::nav
