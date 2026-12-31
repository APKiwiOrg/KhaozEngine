#pragma once

#include "block.hpp"
#include "block_walk.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstdlib>

namespace khaoz::worlddata::nav {

/// Where a point lies between the centre of its cell and the border on its side: zero to one.
struct offset_from_centre {
    int32_t side;
    double part;

    offset_from_centre(float point, float centre, float cell_size) noexcept
        : side(point < centre ? -1 : 1),
          part(std::min(std::abs(static_cast<double>(point) - centre) * 2.0 / cell_size, 1.0)) {}
};

/// What steps and stairs join around the stands of one body, and the heights at which it rests between them. The
/// source gives the body in the block of a column, or nothing for a column that is empty or lacks its block.
template <class Source> class stand_joins {
  public:
    explicit stand_joins(Source& source) noexcept : source_(&source) {}

    /// The stand beside this one that a step, or else the lowest stair, joins with it in either direction.
    [[nodiscard]] std::optional<node> joined(node cell, direction step) const noexcept {
        const auto* from = source_->at({cell.x, cell.z});
        const direction column{cell.x + step.x, cell.z + step.z};
        const auto* there = source_->at(column);
        if (!from || !there)
            return std::nullopt;
        const auto here = place_of(cell);
        const auto surface = from->surface_of(here);
        const auto stands = there->stand_count(in_block_of(column.x), in_block_of(column.z));
        const auto to = direction_to(step);
        if (const auto rank = from->same_layer(surface, here, to); rank < stands) {
            const node next{rank, column.x, column.z};
            const auto back = direction_to({-step.x, -step.z});
            const unsigned out = from->steps(surface);
            const unsigned in = there->steps(there->surface_of(place_of(next)));
            if (((out >> to | in >> back) & 1u) != 0)
                return next;
        }
        for (unsigned rank = 0; rank < stands; ++rank) {
            const node next{static_cast<int32_t>(rank), column.x, column.z};
            if (stair(*from, surface, cell, next) || stair(*there, there->surface_of(place_of(next)), next, cell))
                return next;
        }
        return std::nullopt;
    }

    /// The stand diagonally beside this one that steps and stairs join with it around their corner.
    [[nodiscard]] std::optional<node> across(node cell, direction side) const noexcept { return corner(cell, side)[3]; }

    /// The height at rest in the middle of the column.
    [[nodiscard]] float resting(node cell) const noexcept {
        const auto* body = source_->at({cell.x, cell.z});
        return body ? body->resting(body->surface_of(place_of(cell))) : std::numeric_limits<float>::quiet_NaN();
    }

    /// Half the way up to the stand beside this one, which is the rise at their border.
    [[nodiscard]] double rise_at_border(node cell, direction side) const noexcept {
        const auto beside = joined(cell, side);
        return beside ? (static_cast<double>(resting(*beside)) - resting(cell)) * 0.5 : 0.0;
    }
    /// The rise to the mean height of the cells that meet in a corner.
    [[nodiscard]] double rise_at_corner(node cell, direction side) const noexcept {
        double sum = 0.0;
        int count = 0;
        for (const auto& around : corner(cell, side))
            if (around) {
                sum += resting(*around);
                ++count;
            }
        return sum / count - resting(cell);
    }

    /// From the middle of a column to both borders and the corner on one side.
    struct side_rises {
        double border_x, border_z, corner;
    };
    [[nodiscard]] side_rises rises(node cell, direction side) const noexcept {
        const auto* body = source_->at({cell.x, cell.z});
        const auto at = place_of(cell);
        if (body && in_block(at.x + side.x, at.z + side.z)) {
            const auto surface = body->surface_of(at);
            const unsigned three =
                1u << direction_to({side.x, 0}) | 1u << direction_to({0, side.z}) | 1u << direction_to(side);
            // On most ground its own steps join a stand with those of its rank beside it.
            if ((body->steps(surface) & three) == three && !body->noted(surface)) {
                const auto rests = [&](int x, int z) -> double {
                    return body->resting(body->surface_of({at.x + x, at.z + z, at.rank}));
                };
                const double own = rests(0, 0), along_x = rests(side.x, 0), along_z = rests(0, side.z);
                return {(along_x - own) * 0.5, (along_z - own) * 0.5,
                        (own + along_x + along_z + rests(side.x, side.z)) / 4.0 - own};
            }
        }
        return {rise_at_border(cell, {side.x, 0}), rise_at_border(cell, {0, side.z}), rise_at_corner(cell, side)};
    }

    /// The height at rest at a point of the column of a stand.
    [[nodiscard]] float height_at(node cell, offset_from_centre x, offset_from_centre z) const noexcept {
        const float centre = resting(cell);
        double rise = 0.0;
        if (x.part != 0.0 && z.part != 0.0) {
            const auto [to_x, to_z, to_corner] = rises(cell, {x.side, z.side});
            rise = to_x * x.part + to_z * z.part + (to_corner - to_x - to_z) * x.part * z.part;
        } else if (x.part != 0.0) {
            rise = rise_at_border(cell, {x.side, 0}) * x.part;
        } else if (z.part != 0.0) {
            rise = rise_at_border(cell, {0, z.side}) * z.part;
        }
        // On a centre and on level ground the stored bits stay as they are.
        return rise == 0.0 ? centre : static_cast<float>(static_cast<double>(centre) + rise);
    }

  private:
    using corner_cells = std::array<std::optional<node>, 4>;

    [[nodiscard]] static stand_place place_of(node cell) noexcept {
        return {in_block_of(cell.x), in_block_of(cell.z), static_cast<uint8_t>(cell.layer)};
    }
    [[nodiscard]] static bool stair(const block_body& body, uint32_t surface, node from, node to) noexcept {
        return std::ranges::any_of(body.links(surface), [&](const block_link& link) {
            return link.kind == KHAOZ_NAV_LINK_STAIR && node{link.rank, from.x + link.dx, from.z + link.dz} == to;
        });
    }

    /// The four cells around a corner that a stand is joined with there. A place has one bit for X and one for Z.
    [[nodiscard]] corner_cells corner(node cell, direction side) const noexcept {
        corner_cells cells{cell};
        struct arrival {
            std::size_t place;
            node cell;
        };
        std::array<arrival, 4> reached{{{0, cell}}};
        for (std::size_t next = 0, count = 1; next < count; ++next) {
            const auto [from, at] = reached[next];
            for (std::size_t place = 1; place < cells.size(); ++place) {
                if (cells[place])
                    continue;
                const auto along = [&](std::size_t bit) {
                    return static_cast<int>(place >> bit & 1u) - static_cast<int>(from >> bit & 1u);
                };
                if (const auto found = joined(at, {along(0) * side.x, along(1) * side.z})) {
                    cells[place] = found;
                    reached[count++] = {place, *found};
                }
            }
        }
        return cells;
    }

    Source* source_;
};

} // namespace khaoz::worlddata::nav
