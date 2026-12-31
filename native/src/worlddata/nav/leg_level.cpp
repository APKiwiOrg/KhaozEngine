#include "leg_level.hpp"
#include "line_crossings.hpp"

#include <algorithm>
#include <cmath>

namespace khaoz::worlddata::nav {
namespace {

/// Follows a level by the notes from column to column of a straight line.
class level_way {
  public:
    level_way(level_columns& columns, node start) noexcept
        : columns_(&columns), step_(std::max(static_cast<float>(columns.numbers().step), 0.001F)), last_(start) {
        const auto* body = columns.at({start.x, start.z});
        there_ = body && start.layer >= 0 && start.layer < stand_count(*body, {start.x, start.z});
        if (there_)
            height_ = resting(*body, start);
    }

    /// Whether the way goes on. It ends at a block that is lacking and never begins without its first stand.
    [[nodiscard]] bool open() const noexcept { return there_ && !columns_->lacking(); }
    /// How many columns lie behind the last stand on the level.
    [[nodiscard]] int lost() const noexcept { return lost_; }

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
        for (auto at = *begin; open() && (at.x != end->x || at.z != end->z);) {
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
    [[nodiscard]] bool holds(std::optional<direction> column, float feet) noexcept {
        if (!open())
            return false;
        const auto* body = column ? columns_->at(*column) : nullptr;
        const auto nearest =
            body ? nearest_stand(*body, in_block_of(column->x), in_block_of(column->z), feet) : near_stand{};
        if (body && last_.x == column->x && last_.z == column->z)
            return nearest.rank == last_.layer;
        if (replaced_ && !(column && replaced_->x == column->x && replaced_->z == column->z))
            return false;
        const float distance = std::abs(feet - height_);
        return distance <= step_ && distance < nearest.distance;
    }

  private:
    [[nodiscard]] static stand_place place_of(node stand) noexcept {
        return {in_block_of(stand.x), in_block_of(stand.z), static_cast<uint8_t>(stand.layer)};
    }
    [[nodiscard]] static int32_t stand_count(const block_body& body, direction column) noexcept {
        return static_cast<int32_t>(body.stand_count(in_block_of(column.x), in_block_of(column.z)));
    }
    [[nodiscard]] static float resting(const block_body& body, node stand) noexcept {
        return body.resting(body.surface_of(place_of(stand)));
    }

    /// The rank that the note of the last stand names in a column beside it, or no_rank.
    [[nodiscard]] uint8_t noted(direction step) noexcept {
        const auto* body = columns_->at({last_.x, last_.z});
        if (!body)
            return no_rank;
        const auto place = place_of(last_);
        return body->same_layer(body->surface_of(place), place, direction_to(step));
    }

    void enter(direction column) noexcept {
        const direction step{column.x - last_.x, column.z - last_.z};
        const bool beside = std::abs(step.x) <= 1 && std::abs(step.z) <= 1;
        if (beside && step.x == 0 && step.z == 0)
            return;
        ++lost_;
        const auto rank = beside ? noted(step) : no_rank;
        const auto* body = columns_->at(column);
        if (!body)
            return;
        if (rank < stand_count(*body, column)) {
            take({rank, column.x, column.z}, *body);
            return;
        }
        const auto nearest = nearest_stand(*body, in_block_of(column.x), in_block_of(column.z), height_);
        if (!(nearest.distance <= step_))
            return;
        // Beside the last stand the notes know every stand, so this one is on another level that goes on from here.
        if (beside)
            replaced_ = column;
        else if (!replaced_)
            take({nearest.rank, column.x, column.z}, *body);
    }

    void take(node stand, const block_body& body) noexcept {
        last_ = stand;
        height_ = resting(body, stand);
        replaced_.reset();
        lost_ = 0;
    }

    level_columns* columns_;
    float step_;
    node last_; ///< The last stand on the level.
    float height_{};
    bool there_{};
    int lost_{};
    std::optional<direction> replaced_; ///< Where another level took over at the height of the last stand.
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

/// The way from a point of the leg to the feet: the straight one, or one around a corner that keeps the level longer.
level_way to_the_side(const level_way& along, ground_point leg, ground_point feet) noexcept {
    auto best = along;
    best.walk(leg, feet);
    // A corner is no farther from the leg than the feet, so a current route holds the blocks of these ways too.
    for (const auto corner : {ground_point{feet.x, leg.z}, ground_point{leg.x, feet.z}}) {
        if (best.lost() == 0 || !best.open())
            break;
        auto around = along;
        around.walk(leg, corner);
        around.walk(corner, feet);
        if (around.lost() < best.lost() || !around.open())
            best = around;
    }
    return best;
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

void level_columns::enter(block_place place) noexcept {
    known_ = true;
    place_ = place;
    found_ = nullptr;
    if (holds_) {
        const auto held = std::ranges::find(held_, place, [](const auto& facts) { return facts->place(); });
        if (held != held_.end())
            found_ = &(*held)->bodies()[body_];
    } else if (const auto* loaded = world_->find(place)) {
        found_ = &loaded->bodies[body_];
    }
    if (!found_ && !lacking_ && world_->exists(place))
        lacking_ = place;
}

std::optional<node> stand_under(level_columns& columns, khaoz_nav_vector feet) noexcept {
    const auto column = columns.world().column_of(feet.x, feet.z);
    const auto* body = column && std::isfinite(feet.y) ? columns.at(*column) : nullptr;
    if (!body)
        return std::nullopt;
    const auto rank = nearest_stand(*body, in_block_of(column->x), in_block_of(column->z), feet.y).rank;
    return rank == no_rank ? std::nullopt : std::optional(node{rank, column->x, column->z});
}

bool on_leg_level(level_columns& columns, const route_leg& leg, khaoz_nav_vector feet) noexcept {
    for (const float number : {feet.x, feet.y, feet.z, leg.begin.x, leg.begin.z})
        if (!std::isfinite(number))
            return false;
    const auto& world = columns.world();
    const auto column = world.column_of(feet.x, feet.z);
    const ground_point place = column ? ground_point{feet.x, feet.z} : within_edge(world, {feet.x, feet.z});
    const auto [start, nearest] = nearest_on(leg, world.centers(), place);
    level_way way(columns, start);
    way.walk(world.centers().at(start.x, start.z), nearest);
    return to_the_side(way, nearest, place).holds(column, feet.y);
}

} // namespace khaoz::worlddata::nav
