#pragma once

#include "water_exact.hpp"

#include <optional>
#include <span>
#include <vector>

namespace khaoz::worlddata::map {

struct membership_rect;

namespace paint {
class arithmetic;
}

} // namespace khaoz::worlddata::map

namespace khaoz::worlddata::map::water_geometry {

struct bounds {
    wide_xz minimum;
    wide_xz maximum;
};

struct interval {
    wide_rational minimum;
    wide_rational maximum;
};

struct convex_pair {
    std::span<const wide_xz> subject;
    std::span<const wide_xz> clipper;
};

struct height_split {
    std::optional<std::vector<wide_point>> above;
    std::optional<std::vector<wide_point>> at_or_below;
};

[[nodiscard]] bool overlaps(const membership_rect& left, const membership_rect& right) noexcept;
[[nodiscard]] bool overlaps(paint::arithmetic& math, const bounds& left, const bounds& right);
[[nodiscard]] bool ring_contains(std::span<const wide_xz> ring, wide_xz point);
[[nodiscard]] wide_rational signed_area(water_exact_storage& storage, std::span<const wide_xz> ring);
[[nodiscard]] std::vector<wide_xz> clip_to_rect(water_exact_storage& storage, std::span<const wide_xz> ring,
                                                const bounds& box);
[[nodiscard]] std::vector<wide_xz> clip_convex(water_exact_storage& storage, convex_pair input);
[[nodiscard]] std::vector<wide_xz> clip_to_convex(water_exact_storage& storage, convex_pair input);
[[nodiscard]] std::vector<std::vector<wide_xz>> subtract_convex(water_exact_storage& storage, convex_pair input);
[[nodiscard]] std::optional<interval> chord_at(water_exact_storage& storage, std::span<const wide_xz> ring,
                                               const wide_rational& z);
[[nodiscard]] height_split split_at_height(water_exact_storage& storage, std::span<const wide_point> polygon,
                                           const wide_rational& level);

} // namespace khaoz::worlddata::map::water_geometry
