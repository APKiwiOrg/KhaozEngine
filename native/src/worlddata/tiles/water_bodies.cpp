#include "water_bodies.hpp"

#include "common/fp_scope.hpp"
#include "ground_lattice.hpp"
#include "ground_triangles.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <limits>
#include <span>

namespace khaoz::worlddata::tiles {
namespace {

constexpr float surface_drop_metres = 0.02F;

/// The view needs its catalog.
bool holds_water(const product_view& view, tile_coord tile, product_outcome& outcome) {
    if (!is_drawable(view, tile, outcome))
        return false;
    const auto* material = find_material(*view.catalog, tile_value(view, tile, underlay_layer, outcome));
    return material && material->kind == material_kind::water;
}

/// The highest corner of the rectangles in centimetres, with their far edges. The tiles count from the origin.
std::int32_t rim_cm(const fp::FpScope& scope, const product_view& view, tile_coord origin,
                    std::span<const water_rectangle> body, product_outcome& outcome) {
    std::int32_t rim = std::numeric_limits<std::int32_t>::min();
    for (const auto& [west, south, width, height] : body)
        for (auto z = south; z <= south + height; ++z)
            for (auto x = west; x <= west + width; ++x) {
                const tile_coord corner{wrap_add(origin.x, x), wrap_add(origin.z, z), origin.plane};
                rim = std::max<std::int32_t>(rim, legacy_corner(scope, view, corner, outcome).height_cm);
                if (outcome.failed())
                    return 0;
            }
    return rim;
}

} // namespace

bool is_water(const version& snapshot, tile_coord tile, product_outcome& outcome) {
    return holds_water(product_view_of(snapshot, product_need::catalog), tile, outcome);
}

water_product collect_water(const fp::FpScope& scope, const version& snapshot, region_coord region, std::int32_t plane,
                            product_outcome& outcome) {
    return region_water(scope, product_view_of(snapshot, product_need::catalog), region, plane, outcome);
}

water_product region_water(const fp::FpScope& scope, const product_view& view, region_coord region, std::int32_t plane,
                           product_outcome& outcome) {
    const tile_coord origin{wrap_multiply(region.rx, region_edge), wrap_multiply(region.rz, region_edge), plane};
    std::array<std::uint8_t, std::size_t{region_edge} * region_edge> cells{};
    std::size_t next = 0;
    bool any = false;
    for (std::int32_t z = 0; z < region_edge; ++z)
        for (std::int32_t x = 0; x < region_edge; ++x) {
            const bool water = holds_water(view, {origin.x + x, origin.z + z, plane}, outcome);
            cells.at(next++) = static_cast<std::uint8_t>(water ? 1 : 0);
            any = any || water;
            if (outcome.failed())
                return {};
        }
    if (!any)
        return {};

    auto product = cover_water_mask({cells, region_edge, region_edge}, mask_mode::components);
    for (auto& body : product.bodies) {
        const auto rectangles = std::span(product.rectangles).subspan(body.rectangle_offset, body.rectangle_count);
        const auto rim = rim_cm(scope, view, origin, rectangles, outcome);
        if (outcome.failed())
            return {};
        const float rim_metres = static_cast<float>(rim) * 0.01F;
        body.surface_y_metres = rim_metres - surface_drop_metres;
    }
    for (auto& rectangle : product.rectangles) {
        rectangle.x += origin.x;
        rectangle.z += origin.z;
    }
    return product;
}

} // namespace khaoz::worlddata::tiles
