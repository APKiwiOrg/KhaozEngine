#include "leg_level.hpp"
#include "level_heights.hpp"
#include "line_crossings.hpp"

#include <algorithm>
#include <cmath>

namespace khaoz::worlddata::nav {
namespace {

int32_t stand_count(const block_body& body, direction column) noexcept {
    return static_cast<int32_t>(body.stand_count(in_block_of(column.x), in_block_of(column.z)));
}

struct place_in_column {
    ground_point point;
    direction column;
};

/// Follows a level by the notes from column to column of a straight line.
class level_way {
  public:
    level_way(level_columns& columns, node start) noexcept : columns_(&columns), last_(start) {
        const auto* body = columns.at({start.x, start.z});
        there_ = body && start.layer >= 0 && start.layer < stand_count(*body, {start.x, start.z});
        if (there_)
            stand_on(*body, start);
    }

    /// The way has its first stand and every block so far.
    [[nodiscard]] bool there() const noexcept { return there_; }

    void walk(const place_in_column& from, const place_in_column& to) noexcept {
        const auto end = to.column;
        auto at = from.column;
        if (at.x == end.x && at.z == end.z)
            return;
        const auto& extent = columns_->world().extent();
        const auto first = columns_->world().first_column();
        axis_crossings x, z;
        x.start(at.x - first.x, end.x - first.x, from.point.x, to.point.x, {extent.min_x, extent.cell_size});
        z.start(at.z - first.z, end.z - first.z, from.point.z, to.point.z, {extent.min_z, extent.cell_size});
        while (there_ && (at.x != end.x || at.z != end.z)) {
            const direction step{x.step(z), z.step(x)};
            at = {at.x + step.x, at.z + step.z};
            enter(at);
            if (step.x != 0)
                x.crossed(at.x, end.x);
            if (step.z != 0)
                z.crossed(at.z, end.z);
        }
    }

    /// The stand on which the way ends, when it lies in this column.
    [[nodiscard]] std::optional<stand_here> stand_in(direction column) const noexcept {
        if (!there_ || last_.x != column.x || last_.z != column.z)
            return std::nullopt;
        return stand_here{static_cast<uint8_t>(last_.layer), surface_};
    }

  private:
    [[nodiscard]] static stand_place place_of(node stand) noexcept {
        return {in_block_of(stand.x), in_block_of(stand.z), static_cast<uint8_t>(stand.layer)};
    }
    void stand_on(const block_body& body, node stand) noexcept {
        last_ = stand;
        surface_ = body.surface_of(place_of(stand));
    }

    /// The rank that the note of the last stand names in a column beside it, or no_rank.
    [[nodiscard]] uint8_t noted(direction step) noexcept {
        const auto* body = columns_->at({last_.x, last_.z});
        return body ? body->same_layer(surface_, place_of(last_), direction_to(step)) : no_rank;
    }

    /// Goes on to the next column. A way that needs a missing block ends there.
    void enter(direction column) noexcept {
        const direction step{column.x - last_.x, column.z - last_.z};
        const bool beside = std::abs(step.x) <= 1 && std::abs(step.z) <= 1;
        if (beside && step.x == 0 && step.z == 0)
            return;
        const auto rank = beside ? noted(step) : no_rank;
        const auto* body = columns_->at(column);
        if (!body) {
            there_ = !columns_->missing();
            return;
        }
        // Where the notes name no stand, also behind a hole, any one belongs to another level.
        if (rank < stand_count(*body, column))
            stand_on(*body, {rank, column.x, column.z});
    }

    level_columns* columns_;
    node last_;          ///< The last stand on the level.
    uint32_t surface_{}; ///< The one that it rests on, in its block.
    bool there_{};
};

/// The point of a leg that is nearest to the feet, and the end of the leg where the level begins to be followed.
struct leg_point {
    node start;
    ground_point nearest;
};

leg_point nearest_on(const route_leg& leg, column_centers centers, ground_point feet) noexcept {
    const auto to = centers.at(leg.to.x, leg.to.z);
    const auto from = leg.from ? centers.at(leg.from->x, leg.from->z) : leg.begin;
    const double dx = static_cast<double>(from.x) - to.x;
    const double dz = static_cast<double>(from.z) - to.z;
    const double squared = dx * dx + dz * dz;
    if (squared == 0.0)
        return {leg.to, to};
    const double along = (static_cast<double>(feet.x) - to.x) * dx + (static_cast<double>(feet.z) - to.z) * dz;
    const double part = std::clamp(along / squared, 0.0, 1.0);
    // Without a new level both ends lie on the level of the leg.
    return {part > 0.5 && leg.from && !leg.new_level ? *leg.from : leg.to,
            {static_cast<float>(to.x + part * dx), static_cast<float>(to.z + part * dz)}};
}

/// What the ways from the point of the leg to the feet say, or nothing when none ends on a stand under them.
std::optional<level_answer> said_by_ways(level_columns& columns, const level_way& along, const place_in_column& nearest,
                                         khaoz_nav_vector feet, direction column) noexcept {
    const place_in_column under{{feet.x, feet.z}, column};
    std::optional<level_answer> said;
    // Straight, or around a corner. No corner is farther from the leg than the feet, so a current route holds it too.
    for (const auto& corner : {nearest, place_in_column{{under.point.x, nearest.point.z}, {column.x, nearest.column.z}},
                               place_in_column{{nearest.point.x, under.point.z}, {nearest.column.x, column.z}}}) {
        auto way = along;
        way.walk(nearest, corner);
        way.walk(corner, under);
        if (const auto stand = way.stand_in(column)) {
            const auto here = rests_on(columns, column, feet, *stand);
            if (here == level_answer::yes)
                return here;
            if (said != level_answer::unsure)
                said = here;
        }
        // Without any stand no other way can say yes.
        if (const auto* body = columns.at(column); body && stand_count(*body, column) == 0)
            break;
    }
    return said;
}

} // namespace

std::optional<node> stand_under(level_columns& columns, khaoz_nav_vector feet) noexcept {
    const auto column = columns.world().column_of(feet.x, feet.z);
    if (!column || !std::isfinite(feet.y))
        return std::nullopt;
    const auto rank = columns.nearest(*column, feet.y).rank;
    return rank == no_rank ? std::nullopt : std::optional(node{rank, column->x, column->z});
}

level_answer on_leg_level(level_columns& columns, const route_leg& leg, khaoz_nav_vector feet) noexcept {
    for (const float number : {feet.x, feet.y, feet.z, leg.begin.x, leg.begin.z})
        if (!std::isfinite(number))
            return level_answer::no;
    const auto& world = columns.world();
    const auto on = nearest_on(leg, world.centers(), {feet.x, feet.z});
    level_way along(columns, on.start);
    if (!along.there())
        return level_answer::no;
    const auto column = world.column_of(feet.x, feet.z);
    if (!column)
        return level_answer::unsure;
    if (const auto near = world.column_of(on.nearest.x, on.nearest.z)) {
        const place_in_column nearest{on.nearest, *near};
        along.walk({world.centers().at(on.start.x, on.start.z), {on.start.x, on.start.z}}, nearest);
        if (const auto said = said_by_ways(columns, along, nearest, feet, *column))
            return *said;
    }
    return stand_within_step(columns, *column, feet) ? level_answer::no : level_answer::unsure;
}

} // namespace khaoz::worlddata::nav
