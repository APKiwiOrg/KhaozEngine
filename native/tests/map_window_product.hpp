#pragma once

#include "worlddata/map/scene_acquisition.hpp"
#include "worlddata/map/scene_manifest.hpp"
#include "worlddata/map/scene_source.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map::test_folder {

/// What a window can hold, as far as a comparison of windows looks at it.
enum class compared : std::uint8_t {
    patch,
    room,
    ring,
    wall,
    link,
    storey,
    seat,
    light,
    roof,
    water,
    triangle,
    point_in_room,
    chunk,
    plant
};
constexpr std::array<std::string_view, 14> compared_names{
    "patches", "rooms", "rings", "walls",     "links",  "storeys",          "seats",
    "lights",  "roofs", "water", "triangles", "points", "chunks of plants", "plants"};
using compared_counts = std::array<std::size_t, compared_names.size()>;

/// A refusal with every one of its values.
[[nodiscard]] std::string whole_text(const refusal& error);

/// Everything that a window gives, line by line in the order of the window.
struct window_product {
    std::vector<std::string> lines;
    compared_counts counts{};
};

/// Works out a window to its ground, its water and the room at points in it. Storeys stand at the end in the order of
/// their names, and from a source that knows all of its map only those that a ring of the window names.
[[nodiscard]] window_product product_of(const scene_manifest& manifest,
                                        const std::shared_ptr<const scene_source>& source, const scene_scope& scope,
                                        const scene_acquisition_result& answer);

/// The lines for the room and the roofs at points in a window, on its borders and just inside of them. The scene may
/// hold more than the window.
[[nodiscard]] window_product points_of(const scoped_scene& scene, const space_scope& window);

/// The first lines that differ, with what only one of them has before what only stands in another order.
[[nodiscard]] std::string difference(const std::vector<std::string>& left, const std::vector<std::string>& right);

} // namespace khaoz::worlddata::map::test_folder
