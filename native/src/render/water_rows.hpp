#pragma once

#include "khaoz/khaoz_render.h"

#include <cstddef>
#include <cstring>
#include <span>

namespace khaoz::render {

template <typename Row> Row read_water_row(std::span<const std::byte> rows, std::size_t index) noexcept {
    Row row{};
    std::memcpy(&row, rows.data() + index * sizeof(Row), sizeof(Row));
    return row;
}

inline bool lights_column(const khaoz_render_water_look& look) noexcept { return look.column_extinction[3] != 0.0F; }

inline bool draws_ocean(const khaoz_render_water_look& look) noexcept {
    return look.wave_source == KHAOZ_RENDER_WATER_FFT_OCEAN;
}

inline bool throws_caustics(const khaoz_render_water_look& look) noexcept {
    return look.underwater_caustics != 0 && look.caustic_strength > 0.0F &&
           look.wave_source == KHAOZ_RENDER_WATER_PROCEDURAL;
}

} // namespace khaoz::render
