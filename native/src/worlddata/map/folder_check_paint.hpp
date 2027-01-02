#pragma once

#include "folder_links.hpp"

#include <functional>
#include <memory_resource>
#include <optional>
#include <span>
#include <vector>

namespace khaoz::worlddata::map::check {

/// Who knows the squares that do not come from paint.
struct painted_ground {
    /// The square of a floor that is no such paint itself, or nothing for one of map.json.
    std::function<std::optional<square_place>(link_name floor)> floor;
    /// The square that the indoor span of the paint gives it.
    std::function<square_place(link_name paint)> span;
};

/// The square of each paint in the order of these rows, or nothing for map.json. Every floor hands its square on to the
/// paint on it, so this goes the other way round than the converter.
[[nodiscard]] std::pmr::vector<std::optional<square_place>>
spread_paint(std::span<const linked_paint> paints, const painted_ground& ground, std::pmr::memory_resource* memory);

} // namespace khaoz::worlddata::map::check
