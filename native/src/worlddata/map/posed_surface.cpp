#include "posed_surface.hpp"

#include "exact_affine.hpp"
#include "space_effective_view.hpp"

#include <algorithm>
#include <bit>
#include <cmath>
#include <limits>

namespace khaoz::worlddata::map {
namespace {

double cell_metres(const fp::FpScope& scope, const ground_frame& frame) noexcept {
    exact_value unit;
    exact_value::make(frame.lattice.cell_unit_metres.numerator, frame.lattice.cell_unit_metres.denominator, unit);
    return unit.to_double(scope);
}

bool inverse_cell(turned_location location, lattice_cell& out) noexcept {
    const double x = std::floor(location.x), z = std::floor(location.z);
    constexpr double edge = 0x1p63;
    if (!(x >= -edge && x < edge && z >= -edge && z < edge))
        return false;
    out = {static_cast<std::int64_t>(x), static_cast<std::int64_t>(z)};
    return true;
}

std::int64_t next_corner(std::int64_t value) noexcept {
    // The checked slot origin in C# is followed by an unchecked addition for the far corner.
    return std::bit_cast<std::int64_t>(static_cast<std::uint64_t>(value) + 1);
}

} // namespace

lattice_result<exact_xz> surface_vertex(const fp::FpScope& scope, const ground_frame& frame, const resource_pose* pose,
                                        lattice_address address) noexcept {
    if (auto error = check_frame(frame))
        return std::move(*error);
    if (address.denominator < 1 || address.denominator > 64)
        return refusal(refusal_reason::value_outside_range)
            .resolution_status(invalid_resolution)
            .field_path("denominator")
            .actual_integer(address.denominator)
            .minimum_integer(1)
            .maximum_integer(64);
    exact_xz local;
    if (const auto status = frame_world(frame, address, local); status != exact_status::ok)
        return status;
    return pose != nullptr ? pose->xz(scope, local) : lattice_result<exact_xz>{local};
}

lattice_result<cell_polygon> surface_cell_polygon(const fp::FpScope& scope, const ground_frame& frame,
                                                  const resource_pose* pose, patch_key_view key,
                                                  std::int32_t slot) noexcept {
    const auto x = signed_product(key.slot_x, slot_cells_per_side);
    const auto z = signed_product(key.slot_z, slot_cells_per_side);
    const auto column = x + int128{slot % slot_cells_per_side};
    const auto row = z + int128{slot / slot_cells_per_side};
    if (!fits_int64(x) || !fits_int64(z) || !fits_int64(column) || !fits_int64(row))
        return exact_status::overflow;
    const auto x0 = low_int64(column), z0 = low_int64(row);
    const auto x1 = next_corner(x0), z1 = next_corner(z0);
    const std::array<lattice_address, 4> corners{{{x0, z0, 1}, {x1, z0, 1}, {x1, z1, 1}, {x0, z1, 1}}};

    cell_polygon polygon;
    for (std::size_t i = 0; i < corners.size(); ++i) {
        auto vertex = surface_vertex(scope, frame, pose, corners[i]);
        if (auto* error = std::get_if<refusal>(&vertex))
            return std::move(*error);
        if (const auto* status = std::get_if<exact_status>(&vertex))
            return *status;
        polygon[i] = *std::get_if<exact_xz>(&vertex);
    }
    return polygon;
}

turned_location turn_back(const fp::FpScope& scope, const ground_frame& frame, const effective_transform& pose,
                          exact_xz world) noexcept {
    const auto [s, c] = yaw_sin_cos(scope, pose.yaw_radians);
    const double dx = world.x.to_double(scope) - pose.x, dz = world.z.to_double(scope) - pose.z;
    const double cell = cell_metres(scope, frame);
    const double x = (c * dx - s * dz) / pose.scale / cell;
    const double z = (s * dx + c * dz) / pose.scale / cell;
    return {x, frame.lattice.rows == row_direction::negative_z ? -z : z};
}

bool turned_cell_proof(const fp::FpScope& scope, const ground_frame& frame, const effective_transform& pose,
                       turned_location location) noexcept {
    constexpr double edge_margin = 1.0 / 1024;
    constexpr double minimum_cell = 1.0 / 64;
    constexpr double maximum_reach = pose_world_limit - 1;
    const double column = std::floor(location.x), row = std::floor(location.z);
    const double cell = pose.scale * cell_metres(scope, frame);
    const double reach = cell * (std::abs(column) + std::abs(row) + 4);
    const auto inside = [](double fraction) { return edge_margin <= fraction && fraction <= 1 - edge_margin; };
    return cell >= minimum_cell && std::isfinite(pose.y) && inside(location.x - column) && inside(location.z - row) &&
           std::abs(pose.x) + reach <= maximum_reach && std::abs(pose.z) + reach <= maximum_reach;
}

lattice_result<lattice_rect> surface_cell_range(const fp::FpScope& scope, const ground_frame& frame,
                                                const resource_pose* pose, exact_xz minimum,
                                                exact_xz maximum) noexcept {
    if (pose == nullptr)
        return cell_range(frame, minimum, maximum);
    const auto& transform = pose->transform();
    const std::array<exact_xz, 4> corners{minimum, maximum, exact_xz{minimum.x, maximum.z},
                                          exact_xz{maximum.x, minimum.z}};
    constexpr auto low = std::numeric_limits<std::int64_t>::min();
    constexpr auto high = std::numeric_limits<std::int64_t>::max();
    lattice_rect bounds{high, high, low, low};
    for (const auto& corner : corners) {
        lattice_cell cell{};
        if (!inverse_cell(turn_back(scope, frame, transform, corner), cell))
            return exact_status::overflow;
        bounds = {std::min(bounds.min_x, cell.x), std::min(bounds.min_z, cell.z), std::max(bounds.max_x, cell.x),
                  std::max(bounds.max_z, cell.z)};
    }
    if (bounds.min_x == low || bounds.min_z == low || bounds.max_x > high - 2 || bounds.max_z > high - 2)
        return exact_status::overflow;
    return lattice_rect{bounds.min_x - 1, bounds.min_z - 1, bounds.max_x + 2, bounds.max_z + 2};
}

bool surface_contains(const fp::FpScope& scope, std::span<const exact_xz> polygon, exact_xz point,
                      bool half_open) noexcept {
    int winding = 0;
    for (std::size_t i = 0; i < polygon.size(); ++i) {
        const int cross = exact_affine::orientation(scope, polygon[i], polygon[(i + 1) % polygon.size()], point).sign;
        if (cross == 0) {
            if (half_open && (i == 1 || i == 2))
                return false;
        } else if (winding != 0 && winding != cross) {
            return false;
        } else {
            winding = cross;
        }
    }
    return winding != 0;
}

lattice_result<surface_cells> surface_cell_candidates(const fp::FpScope& scope, const ground_frame& frame,
                                                      const resource_pose* pose, std::string_view surface,
                                                      exact_xz world, const map_effective_view* reads) noexcept {
    surface_cells found{};
    lattice_cell centre{};
    if (pose == nullptr) {
        if (const auto status = cell_under(frame, world, centre); status != exact_status::ok)
            return status;
        found.cells[found.count++] = centre;
        return found;
    }
    const auto turned = turn_back(scope, frame, pose->transform(), world);
    if (!inverse_cell(turned, centre))
        return exact_status::overflow;
    const bool proven = turned_cell_proof(scope, frame, pose->transform(), turned);
    constexpr auto low = std::numeric_limits<std::int64_t>::min();
    if (!proven && (centre.x == low || centre.z == low))
        return exact_status::overflow;
    const int radius = proven ? 0 : 1;
    for (int row = -radius; row <= radius; ++row) {
        for (int column = -radius; column <= radius; ++column) {
            const lattice_cell cell{centre.x + column, centre.z + row};
            const patch_key_view key{surface, floor_slot(cell.x), floor_slot(cell.z)};
            const bool wanted = reads == nullptr || reads->read(key) != nullptr;
            if (proven && !wanted)
                continue;
            // An out-of-range corner refuses the slow search even when its patch was never read.
            auto corners = surface_cell_polygon(scope, frame, pose, key, slot_cell(cell.x, cell.z));
            if (auto* error = std::get_if<refusal>(&corners))
                return std::move(*error);
            if (const auto* status = std::get_if<exact_status>(&corners))
                return *status;
            if (wanted && surface_contains(scope, *std::get_if<cell_polygon>(&corners), world, true))
                found.cells[found.count++] = cell;
        }
    }
    return found;
}

} // namespace khaoz::worlddata::map
