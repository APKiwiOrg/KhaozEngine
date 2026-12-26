#include "ground_lattice.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <limits>
#include <span>

namespace khaoz::worlddata::tiles {
namespace {

constexpr std::int32_t signed_minimum = std::numeric_limits<std::int32_t>::min();

/// The managed search order: owner, west, south, southwest.
struct corner_step {
    bool west, south;
};
constexpr std::array<corner_step, 4> search_order{{{false, false}, {true, false}, {false, true}, {true, true}}};

/// Wraps at the signed minimum, as the managed arithmetic does.
tile_coord step_from(tile_coord tile, corner_step step) noexcept {
    return {wrap_add(tile.x, step.west ? -1 : 0), wrap_add(tile.z, step.south ? -1 : 0), tile.plane};
}

std::int16_t lifted_cm(const tile_geometry& geometry, std::int32_t base_cm, std::int32_t plane) noexcept {
    constexpr std::int32_t lowest = std::numeric_limits<std::int16_t>::min();
    constexpr std::int32_t highest = std::numeric_limits<std::int16_t>::max();
    const auto plane_height_cm = truncate_i32(std::nearbyint(geometry.plane_height * 100.0F));
    return static_cast<std::int16_t>(
        std::clamp(wrap_add(base_cm, wrap_multiply(plane, plane_height_cm)), lowest, highest));
}

corner_sample sample_of(std::int16_t height_cm) noexcept {
    corner_sample sample{};
    sample.height_cm = height_cm;
    sample.height_metres = static_cast<float>(height_cm) * 0.01F;
    return sample;
}

corner_sample owned_corner(const product_view& view, const region_block& body, tile_coord tile,
                           product_outcome& outcome) noexcept {
    const auto index = local_index(tile);
    const auto authored = stored_height(body, tile.plane, index, outcome);
    if (outcome.failed())
        return {};
    const auto source_cm = authored ? *authored : stored_height(body, 0, index, outcome).value_or(0);
    if (outcome.failed())
        return {};
    auto sample = sample_of(authored ? source_cm : lifted_cm(view.geometry, source_cm, tile.plane));
    sample.has_owner = true;
    sample.owner = body.coord;
    sample.source_plane = authored ? tile.plane : 0;
    sample.source_cm = source_cm;
    sample.authored = authored.has_value();
    return sample;
}

/// The tile under a point and the point itself, in tiles.
struct bilinear_cell {
    float tile_x, tile_z;
    std::int32_t west, south;
};

bilinear_cell cell_under(const fp::FpScope& scope, const tile_geometry& geometry, height_request request) noexcept {
    const float tile_x = world_to_tile_x(scope, request.world_x, geometry.tile_size);
    const float tile_z = world_to_tile_z(scope, request.world_z, geometry.tile_size);
    return {tile_x, tile_z, truncate_i32(std::floor(tile_x)), truncate_i32(std::floor(tile_z))};
}

/// Southwest, southeast, northwest, northeast, in the order of the managed reads.
std::array<tile_coord, 4> corners_of(const bilinear_cell& cell, std::int32_t plane) noexcept {
    const auto east = wrap_add(cell.west, 1), north = wrap_add(cell.south, 1);
    return {
        {{cell.west, cell.south, plane}, {east, cell.south, plane}, {cell.west, north, plane}, {east, north, plane}}};
}

} // namespace

corner_result strict_corner(const fp::FpScope&, const product_view& view, tile_coord tile, product_outcome& outcome) {
    if (!check_plane(view, tile.plane, outcome))
        return {};
    corner_result result{};
    result.blocking_owner = region_of(tile.x, tile.z);
    for (const auto step : search_order) {
        if ((step.west && tile.x == signed_minimum) || (step.south && tile.z == signed_minimum))
            continue;
        const auto next = step_from(tile, step);
        const auto region = region_of(next.x, next.z);
        const auto inspected = std::span(result.inspected).first(result.inspected_count);
        if (std::ranges::find(inspected, region) != inspected.end())
            continue;
        result.inspected.at(result.inspected_count++) = region;
        if (const auto* body = view.resident(region)) {
            result.strict = owned_corner(view, *body, next, outcome);
            if (outcome.failed())
                return {};
            result.availability = corner_availability::Available;
            result.blocking_owner = {};
            return result;
        }
        if (view.membership(region) == KHAOZ_TILES_UNLOADED) {
            result.availability = corner_availability::KnownUnloaded;
            result.blocking_owner = region;
            return result;
        }
    }
    return result;
}

corner_sample legacy_corner(const fp::FpScope& scope, const product_view& view, tile_coord tile,
                            product_outcome& outcome) {
    if (!check_plane(view, tile.plane, outcome))
        return {};
    for (const auto step : search_order) {
        const auto next = step_from(tile, step);
        if (const auto* body = view.resident(region_of(next.x, next.z)))
            return owned_corner(view, *body, next, outcome);
    }
    return unsupplied_corner(scope, view, tile.plane, outcome);
}

corner_sample unsupplied_corner(const fp::FpScope&, const product_view& view, std::int32_t plane,
                                product_outcome& outcome) noexcept {
    if (!check_plane(view, plane, outcome))
        return {};
    return sample_of(lifted_cm(view.geometry, 0, plane));
}

corner_result read_corner(const fp::FpScope& scope, const version& snapshot, tile_coord tile, corner_mode mode,
                          product_outcome& outcome) {
    const auto view = product_view_of(snapshot, product_need::world);
    if (mode == corner_mode::strict)
        return strict_corner(scope, view, tile, outcome);
    corner_result result{};
    result.legacy = legacy_corner(scope, view, tile, outcome);
    return result;
}

height_result sample_bilinear(const fp::FpScope& scope, const version& snapshot, height_request request,
                              product_outcome& outcome) {
    return bilinear_height(scope, product_view_of(snapshot, product_need::world), request, outcome);
}

height_result bilinear_height(const fp::FpScope& scope, const product_view& view, height_request request,
                              product_outcome& outcome) {
    const auto cell = cell_under(scope, view.geometry, request);
    const auto corners = corners_of(cell, request.plane);
    std::array<float, 4> metres{};
    for (std::size_t i = 0; i < corners.size(); ++i) {
        metres.at(i) = legacy_corner(scope, view, corners.at(i), outcome).height_metres;
        if (outcome.failed())
            return {};
    }
    const auto [southwest, southeast, northwest, northeast] = metres;
    const float along_x = cell.tile_x - static_cast<float>(cell.west);
    const float along_z = cell.tile_z - static_cast<float>(cell.south);
    const float south_edge = southwest + (southeast - southwest) * along_x;
    const float north_edge = northwest + (northeast - northwest) * along_x;
    return {true, south_edge + (north_edge - south_edge) * along_z};
}

tile_origin region_origin(const product_view& view, region_coord region) noexcept {
    return {wrap_multiply(region.rx, region_edge), wrap_multiply(region.rz, region_edge), view.geometry.tile_size};
}

void add_bilinear_regions(const fp::FpScope& scope, const product_view& view, height_request request,
                          std::vector<region_coord>& regions) {
    for (const auto tile : corners_of(cell_under(scope, view.geometry, request), request.plane))
        for (const auto step : search_order) {
            const auto next = step_from(tile, step);
            regions.push_back(region_of(next.x, next.z));
            if (view.resident(regions.back()))
                break;
        }
}

} // namespace khaoz::worlddata::tiles
