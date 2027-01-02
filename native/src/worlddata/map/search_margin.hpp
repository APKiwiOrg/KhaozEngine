#pragma once

#include <cstdint>

/// How far beside a window the search can find a patch of a floor. Format 10 writes its pages by the same numbers.
namespace khaoz::worlddata::map::search_margin {

/// What a window adds to each side once its edges are rounded out to whole cells.
inline constexpr std::int64_t added_cells = 1;
/// The cells to the side of a turned floor that hold the rounded and the added cell.
inline constexpr double turned_cells = 3;
static_assert(turned_cells * turned_cells >= 2.0 * (added_cells + 1) * (added_cells + 1));
/// The same for paint with a pose of its own, for which the search draws a second box around the turned one.
inline constexpr double posed_paint_cells = 4;
static_assert(posed_paint_cells >= 2.0 * (added_cells + 1));
/// The window of a floor is taken to the nearest float and one further, in both directions of a turned floor.
inline constexpr double float_steps = 4;
/// A step of a float is at most one part of this many of its number.
inline constexpr double float_parts = 0x1p23;
/// What covers the doubles of a pose, in metres.
inline constexpr double least_metres = 1;

} // namespace khaoz::worlddata::map::search_margin
