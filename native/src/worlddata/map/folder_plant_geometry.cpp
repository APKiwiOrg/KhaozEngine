#include "folder_plant_geometry.hpp"

#include "canonical_text.hpp"
#include "folder_pages.hpp"

#include <algorithm>
#include <cmath>

namespace khaoz::worlddata::map {
namespace {

constexpr std::int32_t first_square = -32768;
constexpr std::int32_t last_square = 32767;

std::int32_t clipped_axis(double position) noexcept {
    return static_cast<std::int32_t>(std::floor(std::clamp(
        position / square_metres, static_cast<double>(first_square - 1), static_cast<double>(last_square + 1))));
}

} // namespace

bool plant_square_range::contains(square_place square) const noexcept {
    return square.x >= first.x && square.x <= last.x && square.z >= first.z && square.z <= last.z;
}

std::uint64_t plant_square_range::count() const noexcept {
    if (first.x > last.x || first.z > last.z)
        return 0;
    const auto width = static_cast<std::uint64_t>(last.x - first.x) + 1;
    const auto depth = static_cast<std::uint64_t>(last.z - first.z) + 1;
    return width * depth;
}

bool valid_plant_rectangle(foliage_bounds bounds) noexcept {
    return std::isfinite(bounds.min_x) && std::isfinite(bounds.min_z) && std::isfinite(bounds.max_x) &&
           std::isfinite(bounds.max_z) && bounds.min_x <= bounds.max_x && bounds.min_z <= bounds.max_z;
}

plant_square_range plant_squares(foliage_bounds bounds) noexcept {
    if (!valid_plant_rectangle(bounds))
        return {{0, 0}, {-1, -1}};
    return {{std::max(clipped_axis(bounds.min_x), first_square), std::max(clipped_axis(bounds.min_z), first_square)},
            {std::min(clipped_axis(bounds.max_x), last_square), std::min(clipped_axis(bounds.max_z), last_square)}};
}

bool is_plant_owner(thing_kind kind) noexcept {
    return kind == thing_kind::placement || kind == thing_kind::surface || kind == thing_kind::record ||
           kind == thing_kind::marker;
}

bool page_before(const plant_entry& a, const plant_entry& b) {
    if (a.square != b.square)
        return place_order(a.square, b.square) < 0;
    if (a.layer != b.layer)
        return a.layer < b.layer;
    if (a.kind != b.kind)
        return a.kind < b.kind;
    if (const auto order = canonical_order(a.id, b.id); order != 0)
        return order < 0;
    if (a.home != b.home)
        return place_order(a.home, b.home) < 0;
    if (a.mask_id && b.mask_id)
        return canonical_order(*a.mask_id, *b.mask_id) < 0;
    return !a.mask_id && b.mask_id.has_value();
}

} // namespace khaoz::worlddata::map
