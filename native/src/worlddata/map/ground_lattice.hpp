#pragma once

#include "exact_value.hpp"
#include "surface_records.hpp"

#include <array>

namespace khaoz::worlddata::map {

/// MapLatticeFrame. Datum zero is world y = 0, the only one there is.
struct ground_frame {
    lattice_frame lattice;
    std::uint8_t datum = 0;
};

inline constexpr ground_frame imported_metre_centimetre{{{1, 1}, {1, 100}, row_direction::negative_z}, 0};
inline constexpr std::int64_t slot_cells_per_side = 64;

/// A value of C#, a refusal of C#, or an exception of C# that carries no refusal (overflow of the exact numbers).
template <typename T> using lattice_result = std::variant<T, refusal, exact_status>;

struct lattice_cell {
    std::int64_t x;
    std::int64_t z;
};

struct lattice_rect {
    std::int64_t min_x;
    std::int64_t min_z;
    std::int64_t max_x;
    std::int64_t max_z;
};

[[nodiscard]] bool is_imported_frame(const ground_frame& frame) noexcept;
[[nodiscard]] std::optional<refusal> check_frame(const ground_frame& frame) noexcept;

/// The calls below take a frame that check_frame accepted.
// MapLatticeFrame.WorldXz negates the finished z. Every consumer but the membership preflight needs this order.
exact_status frame_world(const ground_frame& frame, lattice_address address, exact_xz& out) noexcept;
exact_status frame_metres(const ground_frame& frame, exact_value height_units, exact_value& out) noexcept;
/// MapSpaceGeometry.Cell: the lattice cell under a world point of a surface without a transform.
exact_status cell_under(const ground_frame& frame, exact_xz point, lattice_cell& out) noexcept;

[[nodiscard]] constexpr std::int64_t floor_slot(std::int64_t cell) noexcept {
    return cell / slot_cells_per_side - (cell % slot_cells_per_side < 0 ? 1 : 0);
}
[[nodiscard]] constexpr std::int32_t slot_cell(std::int64_t x, std::int64_t z) noexcept {
    const auto side = slot_cells_per_side;
    return static_cast<std::int32_t>((z % side + side) % side * side + (x % side + side) % side);
}

[[nodiscard]] lattice_result<lattice_address> address_of(const ground_frame& frame, exact_xz point) noexcept;
/// The lower and upper corner of one cell of a slot in world XZ.
[[nodiscard]] lattice_result<std::array<exact_xz, 2>> cell_rect(const ground_frame& frame, patch_key_view lattice,
                                                                std::int32_t cell) noexcept;
[[nodiscard]] lattice_result<lattice_rect> cell_range(const ground_frame& frame, exact_xz minimum,
                                                      exact_xz maximum) noexcept;

} // namespace khaoz::worlddata::map
