#include "lowest_corner.hpp"

#include "common/fp_scope.hpp"
#include "ground_lattice.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <limits>
#include <span>
#include <vector>

namespace khaoz::worlddata::tiles {
namespace {

constexpr std::int32_t least = std::numeric_limits<std::int32_t>::min();
constexpr std::int32_t greatest = std::numeric_limits<std::int32_t>::max();

corner_range overlap(const corner_range& left, const corner_range& right) noexcept {
    return {left.plane, std::max(left.x0, right.x0), std::min(left.x1, right.x1), std::max(left.z0, right.z0),
            std::min(left.z1, right.z1)};
}

bool is_empty(const corner_range& range) noexcept { return range.x0 > range.x1 || range.z0 > range.z1; }

std::uint64_t corners_between(std::int32_t first, std::int32_t last) noexcept {
    return static_cast<std::uint64_t>(std::int64_t{last} - first + 1);
}

struct corner_scan {
    const fp::FpScope& scope;
    const product_view& view;
    const corner_range& range;
    product_outcome& outcome;
    corner_minimum found{std::numeric_limits<std::int16_t>::max(), 0};

    void read_region(region_coord region) {
        const auto x = wrap_multiply(region.rx, region_edge), z = wrap_multiply(region.rz, region_edge);
        // The document never looks up a region whose origin wraps, so it supplies nothing where it seems to lie.
        if (region_of(x, z) != region)
            return;
        const auto east = wrap_add(x, region_edge), north = wrap_add(z, region_edge);
        const auto last_x = x + (region_edge - 1), last_z = z + (region_edge - 1);
        const std::array blocks{
            corner_range{range.plane, x, last_x, z, last_z}, corner_range{range.plane, east, east, z, last_z},
            corner_range{range.plane, x, last_x, north, north}, corner_range{range.plane, east, east, north, north}};
        for (const auto& block : blocks) {
            const auto wanted = overlap(block, range);
            if (is_empty(wanted))
                continue;
            const auto owner = region_of(block.x0, block.z0);
            if (owner == region || !view.resident(owner))
                read_block(region, wanted);
            if (outcome.failed())
                return;
        }
    }

    // Up to three seams meet in the southwest corner of a missing region, and each reads it. The first read decides
    // which failure is reported, and only the region that supplies the corner counts it.
    void read_block(region_coord region, const corner_range& block) {
        for (std::int64_t z = block.z0; z <= block.z1; ++z)
            for (std::int64_t x = block.x0; x <= block.x1; ++x) {
                const tile_coord corner{static_cast<std::int32_t>(x), static_cast<std::int32_t>(z), block.plane};
                const auto sample = legacy_corner(scope, view, corner, outcome);
                if (outcome.failed())
                    return;
                found.height_cm = std::min(found.height_cm, sample.height_cm);
                found.corners_read += sample.owner == region ? 1 : 0;
            }
    }
};

struct region_axis {
    std::int32_t primary;
    std::int32_t predecessor;
    std::int32_t last;

    [[nodiscard]] bool has_predecessor() const noexcept { return predecessor < primary || predecessor > last; }

    [[nodiscard]] std::size_t size() const noexcept {
        return static_cast<std::size_t>(last - primary + 1) + (has_predecessor() ? 1U : 0U);
    }

    [[nodiscard]] std::int32_t at(std::size_t offset) const noexcept {
        if (!has_predecessor())
            return primary + static_cast<std::int32_t>(offset);
        if (offset == 0)
            return predecessor;
        return primary + static_cast<std::int32_t>(offset) - 1;
    }
};

bool read_nearby(corner_scan& scan) {
    const auto& range = scan.range;
    const auto first = region_of(range.x0, range.z0), last = region_of(range.x1, range.z1);
    const auto previous = region_of(wrap_add(range.x0, -1), wrap_add(range.z0, -1));
    const region_axis columns{first.rx, previous.rx, last.rx}, rows{first.rz, previous.rz, last.rz};
    const auto count = columns.size() * rows.size();
    if (count == 1) {
        if (scan.view.resident(first))
            scan.read_region(first);
        return true;
    }
    const auto* order = scan.view.order.indexed();
    if (!order || count > scan.view.order.size())
        return false;

    struct candidate {
        region_coord coord;
        block_key position;
    };
    std::array<candidate, 16> nearby{};
    std::vector<candidate> larger;
    std::span<candidate> found(nearby);
    if (count > found.size()) {
        larger.resize(count);
        found = larger;
    }
    std::size_t used = 0;
    for (std::size_t rz = 0; rz < rows.size(); ++rz)
        for (std::size_t rx = 0; rx < columns.size(); ++rx) {
            const region_coord coord{columns.at(rx), rows.at(rz)};
            if (const auto place = order->position_of(coord))
                found[used++] = {coord, *place};
        }
    const auto ordered = found.first(used);
    std::ranges::sort(ordered, {}, &candidate::position);
    for (const auto& entry : ordered) {
        scan.read_region(entry.coord);
        if (scan.outcome.failed())
            break;
    }
    return true;
}

/// The bound of the lattice corners at a region edge. The last region of the domain ends past the signed maximum.
std::int32_t corner_at(std::int64_t region) noexcept {
    return static_cast<std::int32_t>(std::clamp<std::int64_t>(region * region_edge, least, greatest));
}

std::int32_t clamp_corner(double corner, std::int32_t low, std::int32_t high) noexcept {
    if (corner > low && corner < high)
        return static_cast<std::int32_t>(corner);
    return corner >= high ? high : low;
}

} // namespace

corner_minimum lowest_corner(const fp::FpScope& scope, const version& snapshot, corner_range range,
                             product_outcome& outcome) {
    return lowest_corner(scope, product_view_of(snapshot, product_need::world), range, outcome);
}

corner_minimum lowest_corner(const fp::FpScope& scope, const product_view& view, corner_range range,
                             product_outcome& outcome) {
    corner_scan scan{scope, view, range, outcome};
    if (is_empty(range))
        return scan.found;
    if (!read_nearby(scan))
        for (const auto region : view.order) {
            scan.read_region(region);
            if (outcome.failed())
                break;
        }
    if (outcome.failed())
        return {};
    // Every counted corner is a different one, so a larger range holds a corner that no region supplies.
    const wide65 supplied{static_cast<std::uint64_t>(scan.found.corners_read)};
    if (supplied < area(corners_between(range.x0, range.x1), corners_between(range.z0, range.z1))) {
        const auto base = unsupplied_corner(scope, view, range.plane, outcome);
        if (outcome.failed())
            return {};
        scan.found.height_cm = std::min(scan.found.height_cm, base.height_cm);
    }
    return scan.found;
}

loaded_corners::loaded_corners(const product_view& view) noexcept : tile_size_(view.geometry.tile_size) {
    if (view.order.empty())
        return;
    const auto x = std::ranges::minmax(view.order, {}, &region_coord::rx);
    const auto z = std::ranges::minmax(view.order, {}, &region_coord::rz);
    min_x_ = corner_at(x.min.rx);
    max_x_ = corner_at(std::int64_t{x.max.rx} + 1);
    min_z_ = corner_at(z.min.rz);
    max_z_ = corner_at(std::int64_t{z.max.rz} + 1);
}

corner_range loaded_corners::under(const fp::FpScope& scope, const plan_extents& extents,
                                   std::int32_t plane) const noexcept {
    return {plane, clamp_corner(std::floor(world_to_tile_x(scope, extents.min_x, tile_size_)), min_x_, max_x_),
            clamp_corner(std::ceil(world_to_tile_x(scope, extents.max_x, tile_size_)), min_x_, max_x_),
            clamp_corner(std::floor(world_to_tile_z(scope, extents.max_z, tile_size_)), min_z_, max_z_),
            clamp_corner(std::ceil(world_to_tile_z(scope, extents.min_z, tile_size_)), min_z_, max_z_)};
}

} // namespace khaoz::worlddata::tiles
