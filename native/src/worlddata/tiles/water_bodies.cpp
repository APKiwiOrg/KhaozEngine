#include "water_bodies.hpp"

#include "common/fp_scope.hpp"
#include "ground_lattice.hpp"
#include "ground_triangles.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <limits>
#include <optional>
#include <span>

namespace khaoz::worlddata::tiles {
namespace {

constexpr float surface_drop_metres = 0.02F;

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

using settings_layer = std::optional<layer<std::uint8_t>>;

bool is_complete(const layer<std::uint16_t>& ground, const settings_layer& settings) noexcept {
    constexpr auto tiles = std::size_t{region_edge} * region_edge;
    return ground.size() == tiles && (!settings || settings->size() == tiles);
}

/// The water tiles of complete rows, and whether there is one. Neighbouring tiles mostly share their material.
bool mark_water(const catalog_data& catalog, const layer<std::uint16_t>& ground, const settings_layer& settings,
                std::span<std::uint8_t> cells) {
    std::uint16_t known = 0;
    bool wet = false, any = false;
    for (std::size_t i = 0; i < cells.size(); ++i) {
        if (const auto underlay = ground[i]; underlay != known) {
            known = underlay;
            wet = underlay != 0 && water_material(find_material(catalog, underlay), 0);
        }
        if (wet && (!settings || ((*settings)[i] & tile_setting::NoDraw) == 0)) {
            cells[i] = 1;
            any = true;
        }
    }
    return any;
}

} // namespace

bool is_water(const version& snapshot, tile_coord tile, product_outcome& outcome) {
    return is_water(product_view_of(snapshot, product_need::catalog), tile, outcome);
}

bool is_water(const product_view& view, tile_coord tile, product_outcome& outcome) {
    if (!is_drawable(view, tile, outcome))
        return false;
    const auto* material = find_material(*view.catalog, tile_value(view, tile, underlay_layer, outcome));
    return water_material(material, 0);
}

water_product collect_water(const fp::FpScope& scope, const version& snapshot, region_coord region, std::int32_t plane,
                            product_outcome& outcome) {
    return region_water(scope, product_view_of(snapshot, product_need::catalog), region, plane, outcome);
}

water_product region_water(const fp::FpScope& scope, const product_view& view, region_coord region, std::int32_t plane,
                           product_outcome& outcome) {
    if (!check_plane(view, plane, outcome))
        return {};
    const tile_coord origin{wrap_multiply(region.rx, region_edge), wrap_multiply(region.rz, region_edge), plane};
    const auto* body = view.resident(region_of(origin.x, origin.z));
    if (!body)
        return {};
    const auto* rows = plane_at(*body, plane, outcome);
    if (!rows || !rows->underlay)
        return {};
    std::array<std::uint8_t, std::size_t{region_edge} * region_edge> cells{};
    bool any = false;
    if (const auto& ground = *rows->underlay; is_complete(ground, rows->settings))
        any = mark_water(*view.catalog, ground, rows->settings, cells);
    else
        for (std::size_t next = 0; next < cells.size(); ++next) {
            const auto x = static_cast<std::int32_t>(next % region_edge),
                       z = static_cast<std::int32_t>(next / region_edge);
            const bool water = is_water(view, {origin.x + x, origin.z + z, plane}, outcome);
            cells.at(next) = static_cast<std::uint8_t>(water ? 1 : 0);
            any = any || water;
            if (outcome.failed())
                return {};
        }
    if (!any)
        return {};

    auto product = cover_water_mask({cells, region_edge, region_edge}, mask_mode::components);
    for (auto& found : product.bodies) {
        const auto rectangles = std::span(product.rectangles).subspan(found.rectangle_offset, found.rectangle_count);
        const auto rim = rim_cm(scope, view, origin, rectangles, outcome);
        if (outcome.failed())
            return {};
        const float rim_metres = static_cast<float>(rim) * 0.01F;
        found.surface_y_metres = rim_metres - surface_drop_metres;
    }
    for (auto& rectangle : product.rectangles) {
        rectangle.x += origin.x;
        rectangle.z += origin.z;
    }
    return product;
}

} // namespace khaoz::worlddata::tiles
