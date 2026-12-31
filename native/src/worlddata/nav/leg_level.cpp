#include "leg_level.hpp"
#include "line_crossings.hpp"

#include <algorithm>
#include <array>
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
    [[nodiscard]] bool holds(std::optional<direction> column, float feet) const noexcept {
        if (!there_)
            return false;
        const auto nearest = column ? columns_->nearest(*column, feet) : near_stand{};
        if (is_under(column, feet))
            return false;
        if (column && last_.x == column->x && last_.z == column->z)
            return nearest.height == height_; // Two stands can rest at one height.
        if (replaced_ && !(column && replaced_->x == column->x && replaced_->z == column->z))
            return false;
        const float distance = std::abs(feet - height_);
        return distance <= step_ && distance < nearest.distance;
    }

  private:
    /// Whether the body has room between the level and its feet, or a floor that they are nearer to. Between the middle
    /// of a column and a corner a level can fall by one and a half steps, which can be more than the height of a body.
    [[nodiscard]] bool is_under(std::optional<direction> column, float feet) const noexcept {
        const auto& body = columns_->numbers();
        // A capsule is at least as high as it is wide.
        const float room = std::max(static_cast<float>(std::max(body.height, 2.0 * body.radius)), 0.001F);
        return height_ - feet >= std::max(room, 1.5F * step_) ||
               (column && columns_->has_floor_under(*column, height_, feet, room));
    }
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
            last_ = {rank, column.x, column.z};
            height_ = resting(*body, last_);
            replaced_.reset();
        } else if (!replaced_ && columns_->nearest(column, height_).distance <= step_) {
            // The notes name no stand here, also behind a hole, so this one belongs to another level.
            replaced_ = column;
        }
    }

    level_columns* columns_;
    float step_;
    node last_; ///< The last stand on the level.
    float height_{};
    bool there_{};                      ///< The way has its first stand and every block so far.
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
    const block* facts = nullptr;
    if (holds_) {
        const auto held = std::ranges::find(held_, place, [](const auto& facts) { return facts->place(); });
        if (held != held_.end())
            facts = held->get();
    } else if (const auto* loaded = world_->find(place)) {
        facts = loaded->facts.get();
    }
    if (facts) {
        found_ = &facts->bodies()[body_];
        read_ = &facts->read_by(*found_);
    }
    missing_ = !found_ && world_->exists(place);
    if (missing_ && !lacking_)
        lacking_ = place;
}

bool level_columns::has_floor_under(direction column, float height, float feet, float room) noexcept {
    if (!at(column))
        return false;
    const auto [first, count] = read_->column(in_block_of(column.x), in_block_of(column.z));
    for (uint32_t surface = first; surface < first + count; ++surface)
        if (const float floor = read_->height(surface);
            height - floor >= room && std::abs(feet - floor) < height - feet)
            return true;
    return false;
}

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
        return way.holds(column, feet.y);
    });
}

} // namespace khaoz::worlddata::nav
