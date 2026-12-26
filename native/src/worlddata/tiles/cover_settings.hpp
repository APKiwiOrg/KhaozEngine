#pragma once

#include "cover_objects.hpp"
#include "manifest_foliage.hpp"
#include "product_read.hpp"

#include <cstdint>
#include <optional>

namespace khaoz::worlddata::tiles {

/// The foliage layers in the order of the document, none without settings.
[[nodiscard]] const foliage_rows& foliage_of(const version& snapshot);

/// The addresses that GroundCoverDistribution scans for an area, the last ones included. None for an empty area.
struct cover_lattice {
    std::int32_t first_x = 0, last_x = -1, first_z = 0, last_z = -1;
    bool operator==(const cover_lattice&) const = default;
};

/// Nothing when an address leaves the signed 32-bit range or when there are more than 4,000,000 of them.
[[nodiscard]] std::optional<cover_lattice> lattice_over(const fp::FpScope& scope, const cover_area& area,
                                                        float spacing) noexcept;

/// The geometry or the foliage block when it holds a setting that refuses every batch of the region.
[[nodiscard]] std::optional<block_key> refused_setting(const fp::FpScope& scope, const product_view& view,
                                                       region_coord region);

} // namespace khaoz::worlddata::tiles
