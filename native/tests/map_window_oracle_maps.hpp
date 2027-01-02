#pragma once

#include <cstdint>
#include <string>
#include <string_view>
#include <vector>

namespace map_window_oracle {

struct map_border {
    float x;
    float z;
    float cell;
};

enum class map_kind : std::uint8_t {
    grid,
    far_wall,
    far_chain,
    seat,
    paint,
    far_strip,
    far_ring,
    filled,
    turned,
    scaled,
    portal_link,
    plants,
    water,
    buildings,
    split_ceiling,
    cancelled,
    crossed_floors,
    count
};

struct generated_map {
    std::string document;
    std::vector<map_border> borders;
    map_kind kind;
    std::string_view assets;
};

[[nodiscard]] std::string_view kind_name(map_kind kind) noexcept;

/// A floor carries a marker only where no other floor of its height lies, which a map over another one can't promise.
enum class map_use : std::uint8_t { alone, with_others };

[[nodiscard]] generated_map make_map(std::uint32_t seed, map_use use = map_use::alone);
[[nodiscard]] generated_map make_crossed_floors(std::uint32_t sample, bool place_buildings = true);
[[nodiscard]] generated_map make_five_nanometre_grid(std::uint32_t sample);

struct long_fraction_map {
    generated_map map;
    std::uint32_t window_seed;
};
inline constexpr std::uint32_t long_fraction_rows = 22;
[[nodiscard]] long_fraction_map make_long_fraction_map(std::uint32_t row);

[[nodiscard]] std::string make_slanted_soft_map(bool turned);
[[nodiscard]] std::string make_unlinked_opening_map();
[[nodiscard]] generated_map make_moved_seat_map();
/// A paint floor without a transform on a floor that is turned away from the paint's own place.
[[nodiscard]] generated_map make_turned_paint_map();

enum class stair_carrier : std::uint8_t { seam, ring };
[[nodiscard]] std::string make_carried_stair_map(stair_carrier choice, bool distant);

} // namespace map_window_oracle
