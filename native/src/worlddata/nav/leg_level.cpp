#include "leg_level.hpp"
#include "level_heights.hpp"
#include "line_crossings.hpp"

#include <algorithm>
#include <array>
#include <cmath>

namespace khaoz::worlddata::nav {
namespace {

/// Follows a level by the notes from column to column of a straight line.
class level_way {
  public:
    level_way(level_columns& columns, node start) noexcept : columns_(&columns), size_(columns.size()), last_(start) {
        const auto* body = columns.at({start.x, start.z});
        there_ = body && start.layer >= 0 && start.layer < stand_count(*body, {start.x, start.z});
        if (there_)
            stand_on(*body, start);
    }

    void walk(ground_point from, ground_point to) noexcept {
        const auto& world = columns_->world();
        const auto begin = world.column_of(from.x, from.z);
        const auto end = world.column_of(to.x, to.z);
        if (!begin || !end) {
            there_ = false;
            return;
        }
        const auto& extent = world.extent();
        const auto first = world.first_column();
        axis_crossings x, z;
        x.start(begin->x - first.x, end->x - first.x, from.x, to.x, {extent.min_x, extent.cell_size});
        z.start(begin->z - first.z, end->z - first.z, from.z, to.z, {extent.min_z, extent.cell_size});
        for (auto at = *begin; there_ && (at.x != end->x || at.z != end->z);) {
            const direction step{x.step(z), z.step(x)};
            at = {at.x + step.x, at.z + step.z};
            enter(at);
            if (step.x != 0)
                x.crossed(at.x, end->x);
            if (step.z != 0)
                z.crossed(at.z, end->z);
        }
    }

    /// Whether feet at the end of the way are on its level. No column stands for one beyond the edge.
    [[nodiscard]] bool holds(std::optional<direction> column, khaoz_nav_vector feet) const noexcept {
        if (!there_)
            return false;
        const auto ends_in = [&](direction other) { return column && other.x == column->x && other.z == column->z; };
        if (ends_in({last_.x, last_.z}))
            return feet_at_level(*columns_, column, feet,
                                 {height_, stand_here{static_cast<uint8_t>(last_.layer), surface_}});
        if (replaced_ && !ends_in(*replaced_))
            return false;
        return feet_at_level(*columns_, column, feet, {height_, std::nullopt}) &&
               !(column && trail_.in_doubt(columns_->floors(*column), feet.y, size_));
    }

  private:
    [[nodiscard]] static stand_place place_of(node stand) noexcept {
        return {in_block_of(stand.x), in_block_of(stand.z), static_cast<uint8_t>(stand.layer)};
    }
    [[nodiscard]] static int32_t stand_count(const block_body& body, direction column) noexcept {
        return static_cast<int32_t>(body.stand_count(in_block_of(column.x), in_block_of(column.z)));
    }
    void stand_on(const block_body& body, node stand) noexcept {
        last_ = stand;
        surface_ = body.surface_of(place_of(stand));
        height_ = body.resting(surface_);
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
        if (rank < stand_count(*body, column)) {
            stand_on(*body, {rank, column.x, column.z});
            replaced_.reset();
            off_.reset();
            return;
        }
        // The notes name no stand here, also behind a hole, so any one belongs to another level.
        if (!replaced_ && columns_->nearest(column, height_).distance <= size_.step)
            replaced_ = column;
        follow_floors(column);
    }

    void follow_floors(direction column) noexcept {
        if (!off_) {
            off_ = {last_.x, last_.z};
            if (const auto* body = columns_->at(*off_))
                trail_ = {columns_->floors(*off_), body->columns().height(surface_), size_};
        }
        const auto before = columns_->floors(*off_);
        trail_.go_on(before, size_, columns_->floors(column));
        off_ = column;
    }

    level_columns* columns_;
    body_size size_;
    node last_;          ///< The last stand on the level.
    uint32_t surface_{}; ///< The one that it rests on, in its block.
    float height_{};
    bool there_{};                      ///< The way has its first stand and every block so far.
    std::optional<direction> replaced_; ///< Where another level took over at the height of the last stand.
    std::optional<direction> off_;      ///< The last column since then, none of which has a stand of the level.
    floor_trail trail_;                 ///< The floors there.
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

/// Feet beyond the edge count for the nearest column within it.
ground_point within_edge(const path_world& world, ground_point feet) noexcept {
    const auto first = world.first_column();
    const auto size = world.size();
    const auto low = world.centers().at(first.x, first.z);
    const auto high = world.centers().at(first.x + size.x - 1, first.z + size.z - 1);
    return {std::clamp(feet.x, low.x, high.x), std::clamp(feet.z, low.z, high.z)};
}

} // namespace

std::optional<node> stand_under(level_columns& columns, khaoz_nav_vector feet) noexcept {
    const auto column = columns.world().column_of(feet.x, feet.z);
    if (!column || !std::isfinite(feet.y))
        return std::nullopt;
    const auto rank = columns.nearest(*column, feet.y).rank;
    return rank == no_rank ? std::nullopt : std::optional(node{rank, column->x, column->z});
}

bool on_leg_level(level_columns& columns, const route_leg& leg, khaoz_nav_vector feet) noexcept {
    for (const float number : {feet.x, feet.y, feet.z, leg.begin.x, leg.begin.z})
        if (!std::isfinite(number))
            return false;
    const auto& world = columns.world();
    const auto column = world.column_of(feet.x, feet.z);
    const ground_point place = column ? ground_point{feet.x, feet.z} : within_edge(world, {feet.x, feet.z});
    const auto on = nearest_on(leg, world.centers(), place);
    level_way along(columns, on.start);
    along.walk(world.centers().at(on.start.x, on.start.z), on.nearest);
    // Straight, or around a corner. No corner is farther from the leg than the feet, so a current route holds it too.
    const std::array corners{on.nearest, ground_point{place.x, on.nearest.z}, ground_point{on.nearest.x, place.z}};
    return std::ranges::any_of(corners, [&](ground_point corner) {
        auto way = along;
        way.walk(on.nearest, corner);
        way.walk(corner, place);
        return way.holds(column, feet);
    });
}

} // namespace khaoz::worlddata::nav
