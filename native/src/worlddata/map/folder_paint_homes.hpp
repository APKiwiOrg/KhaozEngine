#pragma once

#include "canonical_text.hpp"
#include "folder_names.hpp"

#include <functional>
#include <memory_resource>
#include <optional>
#include <span>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

struct map_pieces;
struct name_table;
class page_sources;

/// The exact bytes of the name of the floor that the row of a floor paints, or nothing when it is no paint.
[[nodiscard]] std::string_view painted_floor_in(const canonical_object& floor);

/// Paint without a transform and the floor that it paints, by their plain names.
struct painted_lead {
    std::string_view paint;
    std::string_view floor;
};

/// Who knows the squares that do not come from paint.
struct paint_neighbours {
    /// The square of a painted floor that is no such paint itself, or nothing for one of map.json. It throws for a name
    /// that nobody living has.
    std::function<std::optional<square_place>(const painted_lead&)> floor;
    /// The square that the indoor span of the paint gives it, or nothing without a span.
    std::function<std::optional<square_place>(const painted_lead&)> span;
};

/// The square of each paint, or nothing for one that stays in map.json. The paint is there once each, in the ordinal
/// order of its names. Every floor is asked once.
[[nodiscard]] std::pmr::vector<std::optional<square_place>>
paint_homes(std::span<const painted_lead> leads, const paint_neighbours& others, std::pmr::memory_resource* memory);

/// Throws folder_refused for paint without a transform that does not stand with the floor that it paints.
void require_paint_beside_floors(const map_pieces& pieces, const name_table& names, const page_sources& sources);

} // namespace khaoz::worlddata::map
