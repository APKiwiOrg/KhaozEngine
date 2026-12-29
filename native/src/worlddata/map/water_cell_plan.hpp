#pragma once

#include "water_domain.hpp"

#include <compare>
#include <cstdint>
#include <exception>
#include <set>
#include <span>
#include <string>
#include <vector>

namespace khaoz::worlddata::map {

struct water_cell_address {
    std::int32_t owner_x;
    std::int32_t owner_z;
    std::int64_t x;
    std::int64_t z;

    auto operator<=>(const water_cell_address&) const = default;
};

struct water_cell_grid {
    float cell_size;
    float tile_size;
};

struct water_cell_selection {
    std::vector<water_cell_address> first_seen;
    std::set<water_cell_address> keys;
};

enum class water_cell_limit : std::uint8_t { candidates, storage_owners, vertices };

struct water_cell_capacity final : std::exception {
    explicit water_cell_capacity(water_cell_limit exhausted) noexcept : limit(exhausted) {}

    [[nodiscard]] const char* what() const noexcept override {
        switch (limit) {
        case water_cell_limit::candidates:
            return "water candidate cells";
        case water_cell_limit::storage_owners:
            return "water storage cells";
        case water_cell_limit::vertices:
            return "water emitted vertices";
        }
        return "water cell capacity";
    }

    water_cell_limit limit;
    refusal finding{refusal_reason::work_capacity_exceeded};
};

[[nodiscard]] std::string water_cell_geometry_policy(water_cell_grid grid);

/// Returns the complete cell extent inside its storage tile.
[[nodiscard]] water_geometry::bounds water_cell_extent(water_exact_storage& storage, water_cell_grid grid,
                                                       water_cell_address address);

[[nodiscard]] water_cell_selection select_water_cells(std::span<const water_convex_part* const> parts,
                                                      const water_geometry::bounds& window, water_cell_grid grid,
                                                      water_pair_budget& pairs, std::int64_t& candidates,
                                                      scene_acquisition_admission::workspace* scene = nullptr);

} // namespace khaoz::worlddata::map
