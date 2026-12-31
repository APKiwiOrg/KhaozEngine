#include "corner_rectangle.hpp"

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

std::int32_t plane_lift(const tile_geometry& geometry, std::int32_t plane) noexcept {
    const auto plane_height_cm = truncate_i32(std::nearbyint(geometry.plane_height * 100.0F));
    return wrap_multiply(plane, plane_height_cm);
}

std::int16_t lift_cm(std::int32_t base_cm, std::int32_t lift) noexcept {
    constexpr std::int32_t lowest = std::numeric_limits<std::int16_t>::min();
    constexpr std::int32_t highest = std::numeric_limits<std::int16_t>::max();
    return static_cast<std::int16_t>(std::clamp(wrap_add(base_cm, lift), lowest, highest));
}

std::int16_t lifted_cm(const tile_geometry& geometry, std::int32_t base_cm, std::int32_t plane) noexcept {
    return lift_cm(base_cm, plane_lift(geometry, plane));
}

void read_owned_run(const product_view& view, const region_block& body, tile_coord start,
                    std::span<std::int16_t> heights, product_outcome& outcome) {
    const auto* data = plane_at(body, start.plane, outcome);
    if (!data)
        return;
    const bool authored = data->heights.has_value();
    if (!authored) {
        data = plane_at(body, 0, outcome);
        if (!data)
            return;
    }
    if (!data->heights) {
        std::ranges::fill(heights, lifted_cm(view.geometry, 0, start.plane));
        return;
    }
    const auto index = local_index(start);
    const auto last = index + static_cast<std::int32_t>(heights.size()) - 1;
    const auto& source = *data->heights;
    if (static_cast<std::size_t>(last) >= source.size()) {
        const auto missing = std::max(index, static_cast<std::int32_t>(source.size()));
        static_cast<void>(check_element(body, authored ? start.plane : 0, KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS, missing,
                                        source.size(), outcome));
        return;
    }
    const std::span values(source.data() + index, heights.size());
    if (authored) {
        std::ranges::copy(values, heights.begin());
    } else {
        const auto lift = plane_lift(view.geometry, start.plane);
        std::ranges::transform(values, heights.begin(), [lift](auto cm) { return lift_cm(cm, lift); });
    }
}

struct corner_band_run {
    const std::int16_t* values;
    std::size_t offset, count;
    std::int32_t lift;
};

/// Fills whole rows of the given width.
bool copy_owned_band(const product_view& view, tile_coord start, std::size_t width, std::span<std::int16_t> heights) {
    const auto rows = heights.size() / width;
    std::array<corner_band_run, 16> runs;
    std::size_t count = 0, offset = 0;
    const auto lift = plane_lift(view.geometry, start.plane);
    const auto local_z = static_cast<std::size_t>(floor_mod(start.z, region_edge));
    while (offset < width) {
        const auto local_x = static_cast<std::size_t>(floor_mod(start.x, region_edge));
        const auto columns = std::min(width - offset, region_edge - local_x);
        const auto* body = view.resident(region_of(start.x, start.z));
        if (!body || count == runs.size() || static_cast<std::size_t>(start.plane) >= body->planes.size())
            return false;
        const auto& authored = body->planes[static_cast<std::size_t>(start.plane)].heights;
        const auto& layer = authored ? authored : body->planes.front().heights;
        const auto first = local_z * region_edge + local_x;
        const auto end = first + ((rows - 1) * region_edge) + columns;
        if (layer && layer->size() < end)
            return false;
        runs[count++] = {layer ? layer->data() + first : nullptr, offset, columns, authored ? 0 : lift};
        offset += columns;
        start.x = wrap_add(start.x, static_cast<std::int32_t>(columns));
    }

    // Every source is resident and long enough, so no read in the band can record a failure.
    for (const auto& run : std::span(runs).first(count)) {
        for (std::size_t row = 0; row < rows; ++row) {
            const auto target = heights.subspan(row * width + run.offset, run.count);
            if (!run.values) {
                std::ranges::fill(target, lift_cm(0, run.lift));
                continue;
            }
            const std::span source(run.values + row * region_edge, run.count);
            if (run.lift == 0)
                std::ranges::copy(source, target.begin());
            else
                std::ranges::transform(source, target.begin(), [&](auto cm) { return lift_cm(cm, run.lift); });
        }
    }
    return true;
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

/// Southwest, southeast, northwest, northeast, in the order of the managed reads.
std::array<tile_coord, 4> corners_of(const bilinear_cell& cell, std::int32_t plane) noexcept {
    const auto east = wrap_add(cell.west, 1), north = wrap_add(cell.south, 1);
    return {
        {{cell.west, cell.south, plane}, {east, cell.south, plane}, {cell.west, north, plane}, {east, north, plane}}};
}

/// True when no corner of the cell can take its height from a second region.
bool reads_one_region(const bilinear_cell& cell) noexcept {
    return region_of(wrap_add(cell.west, -1), wrap_add(cell.south, -1)) ==
           region_of(wrap_add(cell.west, 1), wrap_add(cell.south, 1));
}

float interpolate(const bilinear_cell& cell, const std::array<float, 4>& metres) noexcept {
    const auto [southwest, southeast, northwest, northeast] = metres;
    const float along_x = cell.tile_x - static_cast<float>(cell.west);
    const float along_z = cell.tile_z - static_cast<float>(cell.south);
    const float south_edge = southwest + (southeast - southwest) * along_x;
    const float north_edge = northwest + (northeast - northwest) * along_x;
    return south_edge + (north_edge - south_edge) * along_z;
}

} // namespace

bilinear_cell cell_under(const fp::FpScope& scope, const tile_geometry& geometry, height_request request) noexcept {
    const float tile_x = world_to_tile_x(scope, request.world_x, geometry.tile_size);
    const float tile_z = world_to_tile_z(scope, request.world_z, geometry.tile_size);
    return {tile_x, tile_z, truncate_i32(std::floor(tile_x)), truncate_i32(std::floor(tile_z))};
}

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

void read_corner_row(const fp::FpScope& scope, const product_view& view, tile_coord start,
                     std::span<std::int16_t> heights, product_outcome& outcome) {
    if (!check_plane(view, start.plane, outcome))
        return;
    while (!heights.empty()) {
        const auto local_x = floor_mod(start.x, region_edge);
        const auto count = std::min(heights.size(), static_cast<std::size_t>(region_edge - local_x));
        const auto run = heights.first(count);
        if (const auto* body = view.resident(region_of(start.x, start.z))) {
            read_owned_run(view, *body, start, run, outcome);
        } else {
            auto tile = start;
            for (auto& height : run) {
                height = legacy_corner(scope, view, tile, outcome).height_cm;
                if (outcome.failed())
                    return;
                tile.x = wrap_add(tile.x, 1);
            }
        }
        if (outcome.failed())
            return;
        heights = heights.subspan(count);
        start.x = wrap_add(start.x, static_cast<std::int32_t>(count));
    }
}

void read_corner_rectangle(const fp::FpScope& scope, const product_view& view, tile_coord origin, std::size_t width,
                           std::span<std::int16_t> heights, product_outcome& outcome) {
    if (!check_plane(view, origin.plane, outcome) || width == 0)
        return;
    while (!heights.empty()) {
        const auto local_z = floor_mod(origin.z, region_edge);
        const auto rows = std::min(heights.size() / width, static_cast<std::size_t>(region_edge - local_z));
        auto band = heights.first(rows * width);
        if (rows == 1 || !copy_owned_band(view, origin, width, band)) {
            auto row_origin = origin;
            while (!band.empty()) {
                read_corner_row(scope, view, row_origin, band.first(width), outcome);
                if (outcome.failed())
                    return;
                band = band.subspan(width);
                row_origin.z = wrap_add(row_origin.z, 1);
            }
        }
        heights = heights.subspan(rows * width);
        origin.z = wrap_add(origin.z, static_cast<std::int32_t>(rows));
    }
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

std::span<const std::int16_t> authored_lattice(const region_block* body, std::int32_t plane) noexcept {
    if (!body || static_cast<std::size_t>(plane) >= body->planes.size())
        return {};
    const auto& heights = body->planes[static_cast<std::size_t>(plane)].heights;
    return heights ? std::span(heights->data(), heights->size()) : std::span<const std::int16_t>{};
}

std::optional<float> authored_bilinear(const region_block* body, const bilinear_cell& cell,
                                       std::int32_t plane) noexcept {
    constexpr std::size_t edge = region_edge, last = edge - 1;
    const auto x = static_cast<std::uint32_t>(cell.west) & last, z = static_cast<std::uint32_t>(cell.south) & last;
    if (x == last || z == last)
        return std::nullopt;
    const auto index = z * edge + x;
    const auto heights = authored_lattice(body, plane);
    if (heights.size() <= index + edge + 1)
        return std::nullopt;
    const auto metres = [heights](std::size_t at) { return static_cast<float>(heights[at]) * 0.01F; };
    return interpolate(cell, {metres(index), metres(index + 1), metres(index + edge), metres(index + edge + 1)});
}

height_result bilinear_height(const fp::FpScope& scope, const product_view& view, height_request request,
                              product_outcome& outcome) {
    const auto cell = cell_under(scope, view.geometry, request);
    std::array<float, 4> metres{};
    if (static_cast<std::uint32_t>(request.plane) < static_cast<std::uint32_t>(view.geometry.plane_count)) {
        const auto* body = view.resident(region_of(cell.west, cell.south));
        if (const auto height = authored_bilinear(body, cell, request.plane))
            return {true, *height};
        if (!body && reads_one_region(cell)) {
            metres.fill(unsupplied_corner(scope, view, request.plane, outcome).height_metres);
            return {true, interpolate(cell, metres)};
        }
    }
    const auto corners = corners_of(cell, request.plane);
    for (std::size_t i = 0; i < corners.size(); ++i) {
        metres.at(i) = legacy_corner(scope, view, corners.at(i), outcome).height_metres;
        if (outcome.failed())
            return {};
    }
    return {true, interpolate(cell, metres)};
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
