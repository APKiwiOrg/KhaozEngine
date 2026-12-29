#pragma once

#include "surface_records.hpp"

#include <cstddef>

namespace khaoz::worlddata::map {

/// One piece of a prism's domain: its rectangles first, then its rings.
struct membership_prism_piece {
    const water_domain& domain;
    std::size_t index;

    [[nodiscard]] const water_rect* rectangle() const noexcept {
        return index < domain.rects.size() ? &domain.rects[index] : nullptr;
    }

    [[nodiscard]] std::size_t size() const noexcept {
        return rectangle() != nullptr ? 4 : domain.rings[index - domain.rects.size()].size();
    }

    [[nodiscard]] lattice_address address(std::size_t vertex, bool world_rectangle = false) const noexcept {
        if (const auto* r = rectangle()) {
            const bool reverse = world_rectangle && domain.frame.rows == row_direction::negative_z;
            return {vertex == 0 || vertex == 3 ? r->min_x : r->max_x, (vertex < 2) != reverse ? r->min_z : r->max_z, 1};
        }
        return domain.rings[index - domain.rects.size()][vertex];
    }
};

} // namespace khaoz::worlddata::map
