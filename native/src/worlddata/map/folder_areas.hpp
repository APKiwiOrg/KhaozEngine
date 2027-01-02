#pragma once

#include "folder_names.hpp"
#include "map_text.hpp"
#include "resource_transforms.hpp"
#include "scene_bounds.hpp"
#include "search_margin.hpp"
#include "surface_patch.hpp"

#include "common/fp_scope.hpp"

#include <array>
#include <cstdint>
#include <map>
#include <optional>
#include <span>
#include <string>
#include <vector>

namespace khaoz::worlddata::map {

/// The squares that something touches, and its box in whole centimetres, rounded outward.
struct reach_area {
    /// Both corners belong to it. A thing outside the range of the squares has a first one behind the last one.
    square_place first;
    square_place last;
    /// The lower and the upper corner.
    std::array<std::int64_t, 4> box;

    [[nodiscard]] std::uint64_t squares() const noexcept;
    /// Whether it leaves this square.
    [[nodiscard]] bool leaves(square_place home) const noexcept { return first != home || last != home; }
};

/// The area of a box that is widened already. Both of its ends count.
[[nodiscard]] reach_area widened_area(const scene_box& box);

/// Points on one lattice, and the pose that has moved it.
struct lattice_points {
    lattice_frame frame;
    std::vector<lattice_address> points;
    std::optional<effective_transform> pose;
};

/// The corners of every rectangle and all points of the rings.
[[nodiscard]] lattice_points points_of(const water_domain& domain, const std::optional<effective_transform>& pose);
/// The cells of a patch.
[[nodiscard]] lattice_points points_of(const surface_patch_view& patch, const lattice_frame& frame,
                                       const std::optional<effective_transform>& pose);
/// The points of a record by the floors on which they lie. A strip has only those of its chains. A room, a link and a
/// prism have none.
using floor_points = std::map<std::string, std::vector<lattice_address>, ordinal_less>;
void add_points(floor_points& floors, const topology_record& record);

/// The box of points, widened as the box of every moved thing.
[[nodiscard]] scene_box widened_box(const lattice_points& points);
/// At most eight of these points, with which every box and every area is the same as with all of them.
[[nodiscard]] std::vector<lattice_address> outermost(const lattice_frame& on, std::span<const lattice_address> points,
                                                     const std::optional<effective_transform>& moved_by);
/// The area of points of which at least one stands somewhere. While no pose moves any of them it is exact, and its
/// upper border is outside. Else it is widened.
[[nodiscard]] reach_area area_of(std::span<const lattice_points> parts);
/// The same box with every square that its centimetres touch, both borders counted, because a wall also belongs to the
/// ground that begins where the wall ends.
[[nodiscard]] reach_area with_borders(reach_area area) noexcept;

/// What a search adds around the patch of a floor.
struct search_width {
    /// The metres of a cell of the floor that this one paints, or nothing.
    double painted_cell = 0;
    double cells = search_margin::turned_cells;
};

/// Where a search finds a patch of a floor that stands in a square: its box, wider by what the format gives that floor.
/// Both borders count. The floors of map.json keep area_of, because every reader knows them all.
[[nodiscard]] reach_area search_area(const fp::FpScope& scope, const surface_patch_view& patch,
                                     const lattice_frame& frame, const std::optional<effective_transform>& pose,
                                     search_width width = {});
/// Whether a search takes the box of its turned window on a floor with this pose, so that its rows have the mark.
[[nodiscard]] bool is_turned(const std::optional<effective_transform>& pose) noexcept;
/// How much wider on each side a window looks for the floors with the mark.
[[nodiscard]] double turned_reach(const scene_box& window) noexcept;

} // namespace khaoz::worlddata::map
