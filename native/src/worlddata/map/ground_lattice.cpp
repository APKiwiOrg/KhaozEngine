#include "ground_lattice.hpp"

#include "patch_text.hpp"

#include <limits>

namespace khaoz::worlddata::map {
namespace {

using enum refusal_reason;
constexpr std::uint8_t invalid_resolution = 2;
constexpr std::int32_t max_address_denominator = 64;

exact_value unit(lattice_unit value) noexcept {
    exact_value result;
    exact_value::make(value.numerator, value.denominator, result);
    return result;
}

std::optional<refusal> check_unit(lattice_unit value) noexcept {
    if (value.numerator > 0 && value.denominator > 0)
        return std::nullopt;
    const bool numerator = value.numerator <= 0;
    return refusal(value_outside_range)
        .field_path(numerator ? "numerator" : "denominator")
        .actual_integer(numerator ? value.numerator : value.denominator)
        .minimum_integer(1);
}

bool fits(int128 value) noexcept {
    constexpr auto lowest = std::numeric_limits<std::int64_t>::min();
    constexpr auto highest = std::numeric_limits<std::int64_t>::max();
    return value >= int128{lowest} && value <= int128{highest};
}

std::int64_t narrow(int128 value) noexcept { return std::bit_cast<std::int64_t>(value.bits.low); }

exact_status corner(const ground_frame& frame, std::int64_t x, std::int64_t z, exact_xz& out) noexcept {
    return frame_world(frame, {x, z, 1}, out);
}

} // namespace

bool is_imported_frame(const ground_frame& frame) noexcept {
    const auto& [lattice, datum] = frame;
    const auto& expected = imported_metre_centimetre;
    return lattice.cell_unit_metres.numerator == expected.lattice.cell_unit_metres.numerator &&
           lattice.cell_unit_metres.denominator == expected.lattice.cell_unit_metres.denominator &&
           lattice.height_unit_metres.numerator == expected.lattice.height_unit_metres.numerator &&
           lattice.height_unit_metres.denominator == expected.lattice.height_unit_metres.denominator &&
           lattice.rows == expected.lattice.rows && datum == expected.datum;
}

std::optional<refusal> check_frame(const ground_frame& frame) noexcept {
    if (auto error = check_unit(frame.lattice.cell_unit_metres))
        return error;
    if (auto error = check_unit(frame.lattice.height_unit_metres))
        return error;
    const auto rows = static_cast<std::uint8_t>(frame.lattice.rows);
    const bool bad_rows = rows > 1;
    if (!bad_rows && frame.datum == 0)
        return std::nullopt;
    return refusal(schema_enum_unsupported)
        .resolution_status(invalid_resolution)
        .field_path(bad_rows ? "RowDirection" : "Datum")
        .enum_type(bad_rows ? "MapRowDirection" : "MapHeightDatum")
        .actual_integer(bad_rows ? rows : frame.datum);
}

exact_status frame_world(const ground_frame& frame, lattice_address address, exact_xz& out) noexcept {
    exact_xz point;
    // The compiler's order negates the finished value, so a z of 2^63 overflows before the sign changes.
    auto status = world(unit(frame.lattice.cell_unit_metres), false, address, point);
    if (status == exact_status::ok && frame.lattice.rows == row_direction::negative_z)
        status = point.z.negate(point.z);
    out = status == exact_status::ok ? point : exact_xz{};
    return status;
}

exact_status frame_metres(const ground_frame& frame, exact_value height_units, exact_value& out) noexcept {
    return height_units.multiply(unit(frame.lattice.height_unit_metres), out);
}

exact_status cell_under(const ground_frame& frame, exact_xz point, lattice_cell& out) noexcept {
    const auto size = unit(frame.lattice.cell_unit_metres);
    auto row = point.z;
    if (frame.lattice.rows == row_direction::negative_z) {
        if (const auto status = point.z.negate(row); status != exact_status::ok)
            return status;
    }
    exact_value across, along;
    if (const auto status = point.x.divide_by(size, across); status != exact_status::ok)
        return status;
    if (const auto status = row.divide_by(size, along); status != exact_status::ok)
        return status;
    out = {across.floor(), along.floor()};
    return exact_status::ok;
}

lattice_result<lattice_address> address_of(const ground_frame& frame, exact_xz point) noexcept {
    if (const auto error = check_frame(frame))
        return *error;
    const auto size = unit(frame.lattice.cell_unit_metres);
    exact_value x, z;
    if (const auto status = point.x.divide_by(size, x); status != exact_status::ok)
        return status;
    if (const auto status = point.z.divide_by(size, z); status != exact_status::ok)
        return status;
    if (frame.lattice.rows == row_direction::negative_z) {
        if (const auto status = z.negate(z); status != exact_status::ok)
            return status;
    }
    const auto x_denominator = static_cast<std::uint64_t>(x.denominator());
    const auto z_denominator = static_cast<std::uint64_t>(z.denominator());
    const auto common = gcd(uint128::from(x_denominator), uint128::from(z_denominator)).low;
    const auto denominator = product(x_denominator / common, z_denominator);
    if (denominator > uint128::from(max_address_denominator)) {
        auto error = refusal(value_outside_range)
                         .field_path("denominator")
                         .minimum_integer(1)
                         .maximum_integer(max_address_denominator);
        if (denominator <= uint128::from(std::numeric_limits<std::int64_t>::max()))
            error.actual_integer(static_cast<std::int64_t>(denominator.low));
        return error;
    }
    const auto d = static_cast<std::int64_t>(denominator.low);
    const auto nx = signed_product(x.numerator(), d / x.denominator());
    const auto nz = signed_product(z.numerator(), d / z.denominator());
    if (!fits(nx) || !fits(nz))
        return exact_status::overflow;
    // Each part is reduced against its own denominator, so nothing is common to all three.
    return lattice_address{narrow(nx), narrow(nz), static_cast<std::int32_t>(d)};
}

lattice_result<std::array<exact_xz, 2>> cell_rect(const ground_frame& frame, patch_key_view lattice,
                                                  std::int32_t cell) noexcept {
    const bool unnamed = blank(lattice.surface_id);
    if (unnamed || cell < 0 || cell >= 4096) {
        auto error = refusal(unnamed ? schema_value_required : value_outside_range)
                         .resolution_status(invalid_resolution)
                         .patch(lattice)
                         .field_path(unnamed ? "SurfaceId" : "slotCell");
        if (!unnamed)
            error.actual_integer(cell).minimum_integer(0).maximum_integer(4095);
        return error;
    }
    const auto x = signed_product(lattice.slot_x, slot_cells_per_side) + int128{cell % 64};
    const auto z = signed_product(lattice.slot_z, slot_cells_per_side) + int128{cell / 64};
    if (!fits(signed_product(lattice.slot_x, slot_cells_per_side)) ||
        !fits(signed_product(lattice.slot_z, slot_cells_per_side)) || !fits(x) || !fits(z))
        return exact_status::overflow;
    if (const auto error = check_frame(frame))
        return *error;
    exact_xz first, second;
    if (const auto status = corner(frame, narrow(x), narrow(z), first); status != exact_status::ok)
        return status;
    if (!fits(x + int128{1}) || !fits(z + int128{1}))
        return exact_status::overflow;
    if (const auto status = corner(frame, narrow(x) + 1, narrow(z) + 1, second); status != exact_status::ok)
        return status;
    if (first.z <= second.z)
        return std::array{first, second};
    return std::array{exact_xz{first.x, second.z}, exact_xz{second.x, first.z}};
}

lattice_result<lattice_rect> cell_range(const ground_frame& frame, exact_xz minimum, exact_xz maximum) noexcept {
    if (const auto error = check_frame(frame))
        return *error;
    const bool bad_x = minimum.x > maximum.x;
    if (bad_x || minimum.z > maximum.z) {
        const fp::FpScope scope;
        return refusal(bounds_invalid)
            .resolution_status(invalid_resolution)
            .field_path(bad_x ? "X" : "Z")
            .minimum_number((bad_x ? minimum.x : minimum.z).to_double(scope))
            .maximum_number((bad_x ? maximum.x : maximum.z).to_double(scope));
    }
    const auto size = unit(frame.lattice.cell_unit_metres);
    auto low_z = minimum.z, high_z = maximum.z;
    if (frame.lattice.rows == row_direction::negative_z) {
        exact_value low, high;
        if (const auto status = maximum.z.negate(low); status != exact_status::ok)
            return status;
        if (const auto status = minimum.z.negate(high); status != exact_status::ok)
            return status;
        low_z = low;
        high_z = high;
    }
    exact_value x0, z0;
    if (const auto status = minimum.x.divide_by(size, x0); status != exact_status::ok)
        return status;
    if (const auto status = low_z.divide_by(size, z0); status != exact_status::ok)
        return status;
    if (minimum.x == maximum.x || minimum.z == maximum.z)
        return lattice_rect{x0.floor(), z0.floor(), x0.floor(), z0.floor()};
    exact_value x1, z1;
    if (const auto status = maximum.x.divide_by(size, x1); status != exact_status::ok)
        return status;
    if (const auto status = high_z.divide_by(size, z1); status != exact_status::ok)
        return status;
    return lattice_rect{x0.floor(), z0.floor(), x1.ceiling(), z1.ceiling()};
}

} // namespace khaoz::worlddata::map
