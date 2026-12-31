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

enum class answer : uint8_t { no, yes, unclear };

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
    [[nodiscard]] float in_middle(uint32_t surface) const noexcept { return body_->resting(surface); }
    /// On open ground a stand has its column for itself.
    [[nodiscard]] bool open() const noexcept { return floors().count == 1 && surfaces().count == 1; }

    [[nodiscard]] height_range stored(uint32_t surface) const noexcept {
        const float middle = body_->resting(surface);
        const float spread = body_->spread(surface, in_block_);
        return {middle - spread, middle + spread};
    }
    /// The very height, for which the blocks beside the column can be needed. Then the columns say which one lacks.
    [[nodiscard]] height_range exact(uint8_t rank) const noexcept {
        const auto centres = columns_->world().centers();
        const auto centre = centres.at(column_.x, column_.z);
        const float height =
            stand_joins(*columns_).height_at({rank, column_.x, column_.z}, {feet_.x, centre.x, centres.cell_size},
                                             {feet_.z, centre.z, centres.cell_size});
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
    [[nodiscard]] surface_span surfaces() const noexcept { return body_->columns().column(in_block_.x, in_block_.z); }

    level_columns* columns_;
    const block_body* body_;
    const surface_columns* read_;
    direction column_, in_block_;
    khaoz_nav_vector feet_;
};

/// Compares the feet with a stand and all else in their column. It is only unclear while a height is a range.
template <class Heights> answer compare(const feet_column& at, stand_here stand, float room, Heights heights) noexcept {
    const height_range own_height = heights(stand.rank, stand.surface);
    const auto own = distance(own_height, at.feet());
    if (own_height.low - at.feet() >= room)
        return answer::no;
    bool clear = own_height.high - at.feet() < room;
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
    const auto [lowest, floors] = at.floors();
    for (uint32_t surface = lowest; surface < lowest + floors; ++surface) {
        const float floor = at.read().height(surface);
        const float away = std::abs(floor - at.feet());
        if (away >= own.most)
            continue;
        const auto between = distance(own_height, floor);
        const bool from_middle = std::abs(at.in_middle(stand.surface) - floor) >= room;
        if (!from_middle && between.most < room)
            continue;
        if (away < own.least && (from_middle || between.least >= room))
            return answer::no;
        clear = false;
    }
    return clear ? answer::yes : answer::unclear;
}

} // namespace

bool feet_rest_on(level_columns& columns, direction column, khaoz_nav_vector feet, stand_here stand) noexcept {
    const float room = columns.size().room;
    const feet_column at(columns, column, feet);
    const auto stored = [&](uint8_t, uint32_t surface) { return at.stored(surface); };
    if (at.open() && at.stored(stand.surface).high - feet.y < room)
        return true;
    if (const auto first = compare(at, stand, room, stored); first != answer::unclear)
        return first == answer::yes;
    auto around = columns;
    around.ask_again();
    const feet_column near(around, column, feet);
    const auto exact = compare(near, stand, room, [&](uint8_t rank, uint32_t) { return near.exact(rank); });
    if (const auto place = around.lacking()) {
        columns.lack(*place);
        return false;
    }
    return exact == answer::yes;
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
