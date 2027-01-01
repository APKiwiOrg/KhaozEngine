#pragma once

#include "descent_record.hpp"
#include "world_ground.hpp"

#include <cstdlib>

namespace khaoz::worlddata::nav {

struct drop_facts {
    khaoz_nav_vector from, to; ///< The feet at rest on both ends.
    khaoz_nav_drop_trial trial;
    const block_body* body;
    const block_link* link;
    const descent_names* names;

    /// The record of a drop that leaves this column down a slope.
    [[nodiscard]] std::optional<descent_record> record(direction source) const {
        if (!link->descends())
            return std::nullopt;
        return descent_record(body->descents(), *names, body->way_of(*link), source);
    }
};

/// What a body that is about to drop reads from a view.
class drop_read {
  public:
    drop_read(const world_ground& ground, bool closes_missing) noexcept
        : ground_(&ground), closes_missing_(closes_missing),
          reach_(1 + static_cast<int>(ground.body().radius / ground.world().extent().cell_size)) {}

    /// The drop from one stand to another. Nothing when the view has none, or when a block is missing.
    [[nodiscard]] std::optional<drop_facts> find(node from, node to) const noexcept;

    /// The box around the columns of for_footprint.
    [[nodiscard]] khaoz_nav_column_box box(node stand) const noexcept {
        return {stand.x - reach_, stand.z - reach_, 2 * reach_ + 1, 2 * reach_ + 1};
    }
    /// Visits the box by Z and X. A column beyond the body's radius and half a cell of its middle is empty, because its
    /// block can be one that no route holds.
    template <class Visit> void for_footprint(node stand, Visit visit) const {
        for (int z = -reach_; z <= reach_; ++z)
            for (int x = -reach_; x <= reach_; ++x)
                visit(touched(x, z) ? column(stand.x + x, stand.z + z) : world_columns::column{});
    }

  private:
    [[nodiscard]] bool touched(int x, int z) const noexcept {
        const auto away = [cell = double{ground_->world().extent().cell_size}](int columns) {
            return std::max(std::abs(columns) - 1, 0) * cell;
        };
        const double radius = ground_->body().radius;
        return away(x) * away(x) + away(z) * away(z) <= radius * radius;
    }
    [[nodiscard]] bool closed(int x, int z) const noexcept {
        return closes_missing_ && !ground_->world().find(block_of(x, z));
    }
    [[nodiscard]] world_columns::column column(int x, int z) const noexcept;

    const world_ground* ground_;
    bool closes_missing_;
    int reach_;
};

} // namespace khaoz::worlddata::nav
