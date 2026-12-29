#pragma once

#include "membership_cells.hpp"

#include <cstddef>
#include <span>
#include <vector>

namespace khaoz::worlddata::map {

struct membership_opening {
    const topology_record* record;
    std::size_t cell;
    membership_prepared_triangles triangles;
};

using membership_opening_result = std::variant<std::vector<membership_opening>, membership_prepare_failure>;

[[nodiscard]] membership_opening_result
prepare_openings(const fp::FpScope& scope, const map_effective_view& view,
                 std::span<const topology_record* const> records, const membership_inventory& inventory,
                 const membership_demands& demands, const membership_cells& cells, membership_prepare_limits& limits,
                 membership_face_allowance* faces = nullptr, membership_geometry_counts* counts = nullptr);

[[nodiscard]] std::size_t find_opening(std::span<const membership_opening> openings, const topology_record& opening,
                                       std::size_t cell) noexcept;

} // namespace khaoz::worlddata::map
