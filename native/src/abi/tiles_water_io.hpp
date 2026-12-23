#pragma once

#include "tiles_product_io.hpp"
#include "worlddata/tiles/water_mask.hpp"

#include <algorithm>
#include <array>
#include <cstdint>
#include <vector>

namespace khaoz::worlddata::tiles {

/// Both result arrays, or empty ranges when the buffers record cannot be read.
[[nodiscard]] inline std::array<output_range, 2> water_destinations(const khaoz_tiles_water_buffers* buffers) noexcept {
    if (!valid_span(buffers, 1))
        return {};
    return {output_range(buffers->bodies, buffers->body_capacity),
            output_range(buffers->rectangles, buffers->rectangle_capacity)};
}

/// Reports both required counts, then fills both arrays or neither.
[[nodiscard]] inline khaoz_status copy_water(const water_product& product, bool has_surface,
                                             const khaoz_tiles_water_buffers& buffers,
                                             khaoz_tiles_water_counts& counts) {
    std::vector<khaoz_tiles_water_body> bodies(product.bodies.size());
    std::ranges::transform(product.bodies, bodies.begin(), [&](const water_body& body) {
        return khaoz_tiles_water_body{body.surface_y_metres,
                                      body.rectangle_offset,
                                      body.rectangle_count,
                                      static_cast<std::uint8_t>(has_surface ? 1 : 0),
                                      {}};
    });
    std::vector<khaoz_tiles_water_rectangle> rectangles(product.rectangles.size());
    std::ranges::transform(product.rectangles, rectangles.begin(), [](const water_rectangle& rectangle) {
        return khaoz_tiles_water_rectangle{rectangle.x, rectangle.z, rectangle.width, rectangle.height};
    });
    return copy_product(
        {{bodies, buffers.bodies, buffers.body_capacity, {counts.bodies_written, counts.bodies_required}},
         {rectangles,
          buffers.rectangles,
          buffers.rectangle_capacity,
          {counts.rectangles_written, counts.rectangles_required}}});
}

} // namespace khaoz::worlddata::tiles
