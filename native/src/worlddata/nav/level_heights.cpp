#include "level_heights.hpp"
#include "stand_joins.hpp"

#include <algorithm>
#include <cmath>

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

/// Unclear only says that the exact heights have to be worked out.
enum class answer : uint8_t { no, yes, unsure, unclear };

/// What lies in the column of the feet, and the heights at which the body can rest there.
class feet_column {
  public:
    /// The block of the column has to be there.
    feet_column(level_columns& columns, direction column, khaoz_nav_vector feet) noexcept
        : columns_(&columns), body_(columns.at(column)), read_(columns.read()), column_(column),
          in_block_{in_block_of(column.x), in_block_of(column.z)}, feet_(feet) {}

    [[nodiscard]] float feet() const noexcept { return feet_.y; }
    [[nodiscard]] const surface_columns& read() const noexcept { return *read_; }
    [[nodiscard]] surface_span floors() const noexcept { return read_->column(in_block_.x, in_block_.z); }
    [[nodiscard]] float floor_under(uint32_t surface) const noexcept { return body_->columns().height(surface); }
    /// A stand with steps to all sides rests as its floor slopes, so its height at rest says it.
    [[nodiscard]] bool slope_known(float floor) const noexcept {
        return any_stand([&](uint8_t, uint32_t surface) {
                   return floor_under(surface) == floor && body_->steps(surface) == 0xff;
               }) &&
               !columns_->beside_closed(column_);
    }
    /// On open ground a stand has its column for itself.
    [[nodiscard]] bool open() const noexcept { return floors().count == 1 && surfaces().count == 1; }

    [[nodiscard]] height_range stored(uint32_t surface) const noexcept {
        const float middle = body_->resting(surface);
        const float spread = body_->spread(surface, in_block_);
        return {middle - spread, middle + spread};
    }
    /// How far a floor can rise or fall from the middle of the column to the feet, a step for each cell of its slope.
    [[nodiscard]] float slope() const noexcept {
        const auto [x, z] = offsets();
        return static_cast<float>((x.part + z.part) * 0.5) * columns_->size().step;
    }
    /// The very height, for which the blocks beside the column can be needed. Then the columns say which one lacks.
    [[nodiscard]] height_range exact(uint8_t rank) const noexcept {
        const auto [x, z] = offsets();
        const float height = stand_joins(*columns_).height_at({rank, column_.x, column_.z}, x, z);
        return {height, height};
    }
    /// Calls with the rank and the surface of each stand until one of them ends it.
    template <class Work> bool any_stand(Work work) const noexcept {
        const auto [first, count] = surfaces();
        uint8_t rank = 0;
        for (uint32_t surface = first; surface < first + count; ++surface)
            if (body_->stands(surface) && work(rank++, surface))
                return true;
        return false;
    }

  private:
    struct feet_offsets {
        offset_from_centre x, z;
    };
    [[nodiscard]] feet_offsets offsets() const noexcept {
        const auto centres = columns_->world().centers();
        const auto centre = centres.at(column_.x, column_.z);
        return {{feet_.x, centre.x, centres.cell_size}, {feet_.z, centre.z, centres.cell_size}};
    }
    [[nodiscard]] surface_span surfaces() const noexcept { return body_->columns().column(in_block_.x, in_block_.z); }

    level_columns* columns_;
    const block_body* body_;
    const surface_columns* read_;
    direction column_, in_block_;
    khaoz_nav_vector feet_;
};

/// Compares the feet with a stand and all else in their column. It is only unclear while a height is a range.
template <class Heights>
answer compare(const feet_column& at, stand_here stand, body_size body, Heights heights) noexcept {
    const height_range own_height = heights(stand.rank, stand.surface);
    const auto own = distance(own_height, at.feet());
    if (own_height.low - at.feet() >= body.room)
        return answer::no;
    bool clear = own_height.high - at.feet() < body.room;
    const bool nearer = at.any_stand([&](uint8_t rank, uint32_t surface) {
        if (surface == stand.surface)
            return false;
        const height_range height = heights(rank, surface);
        const auto other = distance(height, at.feet());
        if (other.most < own.least)
            return true;
        if (other.least > own.most)
            return false;
        // Of two at the same distance the lower one counts. Two stands can rest at one height.
        if (other.least == other.most && own.least == own.most)
            return height.low < own_height.low;
        clear = false;
        return false;
    });
    if (nearer)
        return answer::no;
    bool elsewhere = false;
    const float own_floor = at.floor_under(stand.surface);
    const auto [lowest, floors] = at.floors();
    for (uint32_t surface = lowest; surface < lowest + floors; ++surface) {
        const float floor = at.read().height(surface);
        if (floor == own_floor || std::abs(floor - at.feet()) - body.step - body.lift >= own.most ||
            at.slope_known(floor))
            continue;
        // A stand has the height of the body free above it, so nobody stands on ground that lies nearer.
        if (floor > own_floor && floor - own_floor < body.room)
            continue;
        // Only the height in the middle is known. A body can be anywhere on the slope.
        const float slope = at.slope();
        height_range other{floor - slope, floor + slope + body.lift};
        bool all_of_it = true;
        // Under the level it needs its own height below it, right at the feet.
        if (floor < own_floor) {
            const float edge = own_floor + slope;
            const auto [low, high] = at.slope_known(own_floor) ? own_height : height_range{edge, edge};
            all_of_it = low == high || low - body.room >= other.high;
            other.high = std::min(other.high, high - body.room);
        }
        if (other.high < other.low)
            continue;
        const auto away = distance(other, at.feet());
        // The exact height of the level can still take a part of the slope away, or all of it.
        if (!all_of_it) {
            clear &= away.least >= own.most;
            continue;
        }
        if (away.most < own.least)
            return answer::no;
        elsewhere |= away.least < own.least;
        clear &= away.least >= own.most || (away.least < own.least && away.most >= own.most);
    }
    if (!clear)
        return answer::unclear;
    return elsewhere ? answer::unsure : answer::yes;
}

} // namespace

level_answer rests_on(level_columns& columns, direction column, khaoz_nav_vector feet, stand_here stand) noexcept {
    const auto said = [](answer found) {
        return found == answer::yes      ? level_answer::yes
               : found == answer::unsure ? level_answer::unsure
                                         : level_answer::no;
    };
    const auto body = columns.size();
    const feet_column at(columns, column, feet);
    const auto stored = [&](uint8_t, uint32_t surface) { return at.stored(surface); };
    if (at.open() && at.stored(stand.surface).high - feet.y < body.room)
        return level_answer::yes;
    const auto first = compare(at, stand, body, stored);
    if (first != answer::unclear)
        return said(first);
    auto around = columns;
    around.ask_again();
    const feet_column near(around, column, feet);
    // The range of another stand is mostly enough beside the exact height of the own one.
    for (const bool all : {false, true}) {
        const auto found = compare(near, stand, body, [&](uint8_t rank, uint32_t surface) {
            return all || surface == stand.surface ? near.exact(rank) : near.stored(surface);
        });
        if (const auto place = around.lacking()) {
            columns.lack(*place);
            return level_answer::no;
        }
        if (found != answer::unclear)
            return said(found);
    }
    return level_answer::no;
}

bool stand_within_step(level_columns& columns, direction column, khaoz_nav_vector feet) noexcept {
    if (!columns.at(column))
        return false;
    const float step = columns.size().step;
    const feet_column at(columns, column, feet);
    bool clear = true;
    if (at.any_stand([&](uint8_t, uint32_t surface) {
            const auto away = distance(at.stored(surface), feet.y);
            clear &= away.least > step;
            return away.most <= step;
        }))
        return true;
    return !clear && at.any_stand([&](uint8_t rank, uint32_t surface) {
        return distance(at.stored(surface), feet.y).least <= step && distance(at.exact(rank), feet.y).most <= step;
    });
}

} // namespace khaoz::worlddata::nav
