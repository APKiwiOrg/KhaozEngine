#pragma once

#include "path_world.hpp"

namespace khaoz::worlddata::nav {

/// The stands of one body in a list of blocks, or in the few blocks that a drop holds.
class level_columns {
  public:
    level_columns(const path_world& list, uint32_t body) noexcept : world_(&list), body_(body) {}
    /// Only these blocks answer. The list then says where columns lie and which blocks exist.
    level_columns(const path_world& list, uint32_t body, std::span<const std::shared_ptr<const block>> held) noexcept
        : world_(&list), held_(held), body_(body), holds_(true) {}

    [[nodiscard]] const path_world& world() const noexcept { return *world_; }
    [[nodiscard]] const khaoz_nav_body& numbers() const noexcept { return world_->identity().bodies[body_].numbers; }
    /// The body in the block of a column, or nothing for a column that is empty or lacks its block.
    [[nodiscard]] const block_body* at(direction column) noexcept {
        const auto place = block_of(column.x, column.z);
        if (!known_ || place_ != place)
            enter(place);
        return found_;
    }
    /// The stand of a column that is nearest to a height. None in a column that is empty or lacks its block.
    [[nodiscard]] near_stand nearest(direction column, float height) noexcept {
        const auto* body = at(column);
        return body ? nearest_stand(*body, {in_block_of(column.x), in_block_of(column.z)}, height) : near_stand{};
    }
    /// Whether a captured surface leaves this much room below a height and lies nearer to the feet than the height
    /// does.
    [[nodiscard]] bool has_floor_under(direction column, float height, float feet, float room) noexcept;
    /// Whether the last column that was asked lies in a block that exists and is not there.
    [[nodiscard]] bool missing() const noexcept { return missing_; }
    /// The first block that an answer needed and did not find.
    [[nodiscard]] std::optional<block_place> lacking() const noexcept { return lacking_; }
    void ask_again() noexcept {
        lacking_.reset();
        known_ = false;
    }

  private:
    void enter(block_place place) noexcept;

    const path_world* world_;
    std::span<const std::shared_ptr<const block>> held_;
    uint32_t body_;
    bool holds_{};
    bool known_{};
    bool missing_{};
    block_place place_{};
    const block_body* found_{};
    const surface_columns* read_{};
    std::optional<block_place> lacking_;
};

/// The way between two waypoints that a body follows. Its level is the one where it ends.
struct route_leg {
    std::optional<node> from; ///< Nothing on the way to the first waypoint.
    ground_point begin;       ///< Where that way began.
    node to;
    bool new_level; ///< The way leaves the level of the stand where it begins.
};

/// The stand whose height at rest is nearest to the feet, in their column. Nothing also when its block is lacking.
[[nodiscard]] std::optional<node> stand_under(level_columns& columns, khaoz_nav_vector feet) noexcept;

/// Whether a body is on the level of its leg by one of the ways to its feet. False also when a block is lacking.
[[nodiscard]] bool on_leg_level(level_columns& columns, const route_leg& leg, khaoz_nav_vector feet) noexcept;

} // namespace khaoz::worlddata::nav
