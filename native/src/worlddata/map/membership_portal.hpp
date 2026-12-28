#pragma once

#include "membership_cells.hpp"

#include <array>
#include <cstddef>
#include <span>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

struct membership_portal_segment {
    exact_xz start;
    exact_xz end;
    exact_affine line;
    std::vector<std::byte> coefficients;
    membership_prepared_triangles height;
    std::array<std::size_t, 8> cells{};
    std::size_t cell_count = 0;

    [[nodiscard]] bool contains(const fp::FpScope& scope, exact_xz point) const noexcept;
};

struct membership_prepared_portal {
    const topology_record* record;
    bool ignored;
    std::vector<membership_portal_segment> interval;
    std::vector<membership_portal_segment> bottom;
    std::vector<membership_portal_segment> top;

    [[nodiscard]] bool incident(const fp::FpScope& scope, exact_xz point) const noexcept;
    [[nodiscard]] static const membership_portal_segment*
    select(const fp::FpScope& scope, std::span<const membership_portal_segment> segments, exact_xz point) noexcept;
};

using membership_portal_result = std::variant<membership_prepared_portal, membership_prepare_failure>;

[[nodiscard]] membership_portal_result prepare_portal(const fp::FpScope& scope, const map_effective_view& view,
                                                      const topology_record& record,
                                                      std::span<const topology_record* const> records,
                                                      const membership_inventory& inventory,
                                                      const membership_cells& cells, std::size_t& bytes);

} // namespace khaoz::worlddata::map
