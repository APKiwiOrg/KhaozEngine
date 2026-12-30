#include "water_region_cells.hpp"

#include "membership_patch_geometry.hpp"
#include "paint_clip.hpp"
#include "water_cell_rounding.hpp"

#include <algorithm>
#include <memory_resource>

namespace khaoz::worlddata::map {
namespace {

wide_rational metres(lattice_unit ratio, std::int64_t units) {
    exact_value unit;
    if (exact_value::rational_product(ratio.numerator, units, int128{ratio.denominator}, unit) != exact_status::ok)
        throw paint::precision_error{};
    return wide_rational::from(unit);
}

lattice_cell centre_cell(paint::arithmetic& math, const std::array<wide_xz, 3>& ring, const wide_rational& unit,
                         bool negative_z) {
    const auto three = wide_rational::from(3);
    const auto x = math.divide(math.add(math.add(ring[0].x, ring[1].x), ring[2].x), three);
    const auto z = math.divide(math.add(math.add(ring[0].z, ring[1].z), ring[2].z), three);
    return {water_cell_floor(math.divide(x, unit)), water_cell_floor(math.divide(negative_z ? z.negate() : z, unit))};
}

wide_rational lowest(const surface_patch_view& patch, patch_cell local, lattice_unit unit) {
    const auto heights = heights_of(patch, local.x, local.z);
    return metres(unit, std::min({heights.sw, heights.se, heights.nw, heights.ne}));
}

} // namespace

water_region_cells::water_region_cells(const map_effective_view& view, const water_bound_read& read,
                                       water_exact_storage& storage)
    : frame_(read.frame) {
    if (!frame_)
        return;
    const auto frame = *frame_;
    exact_unit_ = metres(frame.lattice.cell_unit_metres, 1);
    const auto negative_z = frame.lattice.rows == row_direction::negative_z;
    auto& memory = *std::pmr::new_delete_resource();
    for (const auto& bound : read.geometry.faces) {
        auto triangle = bound.vertices;
        std::array ring{wide_point::from(triangle[0]).xz(), wide_point::from(triangle[1]).xz(),
                        wide_point::from(triangle[2]).xz()};
        auto area = water_geometry::signed_area(storage, ring);
        if (area.sign() == 0)
            continue;
        if (area.sign() < 0) {
            std::swap(ring[1], ring[2]);
            std::swap(triangle[1], triangle[2]);
            area = area.negate();
        }

        paint::arithmetic math(memory);
        const auto cell = centre_cell(math, ring, exact_unit_, negative_z);
        const auto minimum_y = std::min({triangle[0].y, triangle[1].y, triangle[2].y});
        cells_[{cell.x, cell.z}].faces.push_back({triangle, ring, area, wide_rational::from(minimum_y)});
    }
    for (const auto& tag : read.geometry.compatibility) {
        const auto found = view.patch(tag.patch);
        if (found.payload != nullptr) {
            const auto& patch = found.payload->data();
            const auto local = patch_coordinates(patch, tag.slot);
            const auto x =
                signed_product(tag.patch.slot_x, slot_cells_per_side) + int128{tag.slot % slot_cells_per_side};
            const auto z =
                signed_product(tag.patch.slot_z, slot_cells_per_side) + int128{tag.slot / slot_cells_per_side};
            if (!fits_int64(x) || !fits_int64(z))
                throw paint::precision_error{};
            cells_[{low_int64(x), low_int64(z)}].legacy = lowest(patch, local, frame.lattice.height_unit_metres);
        }
    }
}

lattice_rect water_region_cells::range(const water_geometry::bounds& box) const {
    paint::arithmetic math(*std::pmr::new_delete_resource());
    const auto first_x = math.divide(box.minimum.x, exact_unit_);
    const auto last_x = math.divide(box.maximum.x, exact_unit_);
    auto first_z = math.divide(box.minimum.z, exact_unit_);
    auto last_z = math.divide(box.maximum.z, exact_unit_);
    if (const auto& frame = frame_; frame && frame->lattice.rows == row_direction::negative_z) {
        std::swap(first_z, last_z);
        first_z = first_z.negate();
        last_z = last_z.negate();
    }
    return {water_cell_floor(first_x), water_cell_floor(first_z), water_cell_ceiling(last_x),
            water_cell_ceiling(last_z)};
}

water_geometry::interval water_region_cells::row_edges(water_exact_storage& storage, std::int64_t row) const {
    auto lo = edge(storage, row);
    auto hi = edge(storage, row + 1);
    if (const auto& frame = frame_; frame && frame->lattice.rows == row_direction::negative_z)
        return {hi.negate(), lo.negate()};
    return {lo, hi};
}

wide_rational water_region_cells::edge(water_exact_storage& storage, std::int64_t coordinate) const {
    paint::arithmetic math(*std::pmr::new_delete_resource());
    return storage.keep(math.multiply(wide_rational::from(coordinate), exact_unit_));
}

const water_region_cell* water_region_cells::find(lattice_cell cell) const noexcept {
    const auto found = cells_.find({cell.x, cell.z});
    return found == cells_.end() ? nullptr : &found->second;
}

} // namespace khaoz::worlddata::map
