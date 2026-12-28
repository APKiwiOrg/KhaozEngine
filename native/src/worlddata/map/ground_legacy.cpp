#include "ground_legacy.hpp"
#include "common/fp_scope.hpp"

#include <cmath>
#include <limits>

namespace khaoz::worlddata::map {
namespace {

/// The managed conversion saturates and turns NaN into zero.
std::int64_t saturated(float value) noexcept {
    if (std::isnan(value))
        return 0;
    if (value >= 0x1p63F)
        return std::numeric_limits<std::int64_t>::max();
    if (value <= -0x1p63F)
        return std::numeric_limits<std::int64_t>::min();
    return static_cast<std::int64_t>(value);
}

bool small(std::int32_t height) noexcept {
    return height >= std::numeric_limits<std::int16_t>::min() && height <= std::numeric_limits<std::int16_t>::max();
}

} // namespace

float legacy_bilinear(const fp::FpScope&, cell_corners centimetres, float fx, float fz) noexcept {
    const float h00 = static_cast<float>(centimetres.sw) * 0.01F, h10 = static_cast<float>(centimetres.se) * 0.01F,
                h01 = static_cast<float>(centimetres.nw) * 0.01F, h11 = static_cast<float>(centimetres.ne) * 0.01F;
    const float south = h00 + (h10 - h00) * fx;
    const float north = h01 + (h11 - h01) * fx;
    return south + (north - south) * fz;
}

legacy_height legacy_height_metres(const ground_surface& surface, const surface_patch& patch, exact_xz world) noexcept {
    constexpr auto legacy = static_cast<std::uint8_t>(presence_policy::legacy_tile_world);
    const auto& data = patch.data();
    if (!is_imported_frame(surface.frame) || surface.policy != legacy || surface.id != data.key.surface_id)
        return {legacy_status::surface_mismatch, 0};
    const auto tx = world.x;
    exact_value tz;
    if (world.z.negate(tz) != exact_status::ok)
        return {legacy_status::overflow, 0};
    const auto x0 = tx.floor(), z0 = tz.floor();
    const auto local_x =
        int128{x0} - signed_product(data.key.slot_x, slot_cells_per_side) - int128{data.rectangle.min_x};
    const auto local_z =
        int128{z0} - signed_product(data.key.slot_z, slot_cells_per_side) - int128{data.rectangle.min_z};
    if (local_x < int128{0} || local_x >= int128{data.rectangle.width} || local_z < int128{0} ||
        local_z >= int128{data.rectangle.depth})
        return {legacy_status::cell_outside_patch, 0};
    const auto heights =
        heights_of(data, static_cast<std::int32_t>(local_x.bits.low), static_cast<std::int32_t>(local_z.bits.low));
    if (!small(heights.sw) || !small(heights.se) || !small(heights.nw) || !small(heights.ne))
        return {legacy_status::height_out_of_range, 0};
    exact_value whole_x, whole_z, fx, fz;
    exact_value::make(x0, 1, whole_x);
    exact_value::make(z0, 1, whole_z);
    if (tx.subtract(whole_x, fx) != exact_status::ok || tz.subtract(whole_z, fz) != exact_status::ok)
        return {legacy_status::overflow, 0};
    const fp::FpScope scope;
    return {legacy_status::ok, legacy_bilinear(scope, heights, fx.to_single(), fz.to_single())};
}

support_grid::support_grid(const ground_frame& frame) noexcept
    : flipped_(frame.lattice.rows == row_direction::negative_z) {
    exact_value unit;
    exact_value::make(frame.lattice.cell_unit_metres.numerator, frame.lattice.cell_unit_metres.denominator, unit);
    cell_ = unit.to_single();
}

cell_fraction support_grid::tile(float_xz world) const noexcept {
    return {world.x / cell_, flipped_ ? -world.z / cell_ : world.z / cell_};
}

lattice_location support_grid::locate(const fp::FpScope&, float_xz world) const noexcept {
    const auto [tx, tz] = tile(world);
    const auto x = saturated(std::floor(tx)), z = saturated(std::floor(tz));
    return {x, z, tx - static_cast<float>(x), tz - static_cast<float>(z)};
}

cell_fraction support_grid::local_in(const fp::FpScope&, float_xz world, lattice_cell cell) const noexcept {
    const auto [tx, tz] = tile(world);
    return {tx - static_cast<float>(cell.x), tz - static_cast<float>(cell.z)};
}

} // namespace khaoz::worlddata::map
