#include "level_floors.hpp"

#include <algorithm>
#include <cmath>

namespace khaoz::worlddata::nav {
namespace {

/// A step between two floors, and what rounding can add to it.
bool within_step(float a, float b, float step) noexcept { return std::abs(a - b) <= step + 0.001F; }

template <class Test> bool any_floor(const column_floors& column, uint32_t chosen, Test test) noexcept {
    for (uint32_t floor = 0; floor < std::min(column.count(), column_floors::most); ++floor)
        if ((chosen >> floor & 1u) != 0 && test(column.height(floor)))
            return true;
    return false;
}

} // namespace

column_floors::column_floors(const surface_columns& read, const block_body& body, direction in_block) noexcept
    : read_(&read), span_(read.column(in_block.x, in_block.z)) {
    const auto& ranked = body.columns();
    const auto [first, count] = ranked.column(in_block.x, in_block.z);
    for (uint32_t surface = first; surface < first + count; ++surface)
        for (uint32_t floor = 0; body.stands(surface) && floor < std::min(span_.count, most); ++floor)
            if (height(floor) == ranked.height(surface))
                stands_ |= 1u << floor;
}

bool floor_trail::apart(float a, float b, body_size body) noexcept {
    const float between = std::abs(a - b);
    return between > 0.0F && between >= body.room - body.step;
}

floor_trail::floor_trail(const column_floors& column, float stand, body_size body) noexcept : last_(stand) {
    for (uint32_t floor = 0; floor < std::min(column.count(), column_floors::most); ++floor)
        (apart(column.height(floor), stand, body) ? other_ : level_) |= 1u << floor;
}

void floor_trail::go_on(const column_floors& from, body_size body, const column_floors& to) noexcept {
    const auto leads_to = [&](uint32_t floors, float height) {
        return any_floor(from, floors, [&](float before) { return within_step(before, height, body.step); });
    };
    uint32_t level = 0, other = 0, open = 0;
    for (uint32_t floor = 0; floor < std::min(to.count(), column_floors::most); ++floor) {
        const auto bit = 1u << floor;
        if (to.stands(floor)) {
            other |= bit;
            continue;
        }
        open |= bit;
        if (leads_to(level_, to.height(floor)))
            level |= bit;
        if (leads_to(other_, to.height(floor)))
            other |= bit;
    }
    for (uint32_t floor = 0; floor < std::min(to.count(), column_floors::most); ++floor) {
        const auto bit = 1u << floor;
        const auto is_apart = [&](float height) { return apart(height, to.height(floor), body); };
        const auto close = [&](float height) { return !is_apart(height); };
        if ((open & bit) != 0 && (level & bit) == 0 && (level == 0 ? is_apart(last_) : !any_floor(to, level, close)))
            other |= bit;
    }
    level_ = level;
    other_ = other;
}

bool floor_trail::in_doubt(const column_floors& column, float feet, body_size body) const noexcept {
    for (uint32_t floor = 0; floor < std::min(column.count(), column_floors::most); ++floor) {
        const float height = column.height(floor);
        if (column.stands(floor) || !within_step(height, feet, body.step))
            continue;
        if ((other_ >> floor & 1u) != 0 ||
            any_floor(column, level_, [&](float reached) { return apart(reached, height, body); }))
            return true;
    }
    return false;
}

} // namespace khaoz::worlddata::nav
