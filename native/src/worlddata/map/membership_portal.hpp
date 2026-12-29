#pragma once

#include "membership_cells.hpp"

#include <array>
#include <cstddef>
#include <map>
#include <memory>
#include <span>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

struct membership_portal_line {
    exact_xz start;
    exact_xz end;
    exact_affine equation;
    std::vector<std::byte> coefficients;

    [[nodiscard]] bool contains(const fp::FpScope& scope, exact_xz point) const noexcept;
};

struct membership_portal_segment {
    membership_portal_line line;
    membership_triangle height;
    std::vector<std::byte> coefficients;
    std::array<std::size_t, 8> cells{};
    std::size_t cell_count = 0;
};

using membership_band_segments = std::vector<membership_portal_segment>;
using membership_portal_bands =
    std::map<record_ref, std::shared_ptr<const membership_band_segments>, record_reference_less>;

struct membership_prepared_portal {
    const topology_record* record;
    bool ignored;
    std::vector<membership_portal_line> interval;
    std::span<const membership_portal_segment> bottom;
    std::span<const membership_portal_segment> top;
    std::shared_ptr<const membership_band_segments> lower_band;
    std::shared_ptr<const membership_band_segments> upper_band;

    [[nodiscard]] bool incident(const fp::FpScope& scope, exact_xz point) const noexcept;
    [[nodiscard]] static const membership_portal_segment*
    select(const fp::FpScope& scope, std::span<const membership_portal_segment> segments, exact_xz point) noexcept;
};

using membership_portal_result = std::variant<membership_prepared_portal, membership_prepare_failure>;

[[nodiscard]] membership_portal_result
prepare_portal(const fp::FpScope& scope, const map_effective_view& view, const topology_record& record,
               const portal_prism_spaces& prisms, membership_portal_bands& bands, const membership_inventory& inventory,
               const membership_cells& cells, std::size_t& bytes, membership_byte_refusal* byte_refusal = nullptr,
               membership_geometry_counts* counts = nullptr);

} // namespace khaoz::worlddata::map
