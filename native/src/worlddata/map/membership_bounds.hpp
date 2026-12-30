#pragma once

#include "membership_openings.hpp"
#include "space_lower_cell.hpp"

#include <array>
#include <cstddef>
#include <optional>
#include <span>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

struct membership_bound_plan {
    std::size_t cell = no_membership_cell;
    std::size_t opening = no_membership_cell;
    membership_status status = membership_status::missing_geometry;
    /// The cell leaves its height to the old recipe. Its tag follows from the cell.
    bool legacy = false;
    bool validates_patch = false;
    /// The bound names an opening that is not its face, and the released count takes the cell's faces again.
    bool counts_again = false;
};

struct membership_bound_table {
    const effective_surface* surface = nullptr;
    membership_bound_plan absent;
    std::vector<membership_bound_plan> by_cell;

    [[nodiscard]] const membership_bound_plan& plan(const fp::FpScope& scope, const map_effective_view& view,
                                                    const membership_cells& cells, exact_xz point) const noexcept;
};

struct membership_footprint {
    const topology_record* record;
    const effective_surface* lattice;
    std::vector<cell_polygon> polygons;
    std::array<membership_bound_table, 2> bounds;

    [[nodiscard]] bool contains(const fp::FpScope& scope, exact_xz point) const noexcept;
};

using membership_footprint_result = std::variant<membership_footprint, membership_prepare_failure>;

[[nodiscard]] membership_footprint_result
prepare_footprint(const fp::FpScope& scope, const map_effective_view& view, const membership_bound_demand& demand,
                  const membership_cells& cells, std::span<const membership_opening> openings,
                  const membership_inventory& inventory, std::size_t& bytes,
                  membership_byte_refusal* byte_refusal = nullptr, membership_geometry_counts* counts = nullptr);

} // namespace khaoz::worlddata::map
