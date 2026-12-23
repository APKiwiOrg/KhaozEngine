#include "water_images.hpp"

#include "frame_packet.hpp"

#include <cstring>

namespace khaoz::render {
namespace {

constexpr uint32_t accepted_parts = KHAOZ_RENDER_WATER_PLANES;

template <typename Row> Row read_row(std::span<const std::byte> rows, std::size_t index) noexcept {
    Row row{};
    std::memcpy(&row, rows.data() + index * sizeof(Row), sizeof(Row));
    return row;
}

bool displaces(const khaoz_render_water_look& look) noexcept {
    return look.swell_amplitude > 0.0F && look.swell_wavelength > 0.0F;
}

bool draws_natively(const khaoz_render_water_plane& plane, const khaoz_render_water_look& look) noexcept {
    return look.wave_source == KHAOZ_RENDER_WATER_PROCEDURAL &&
           (!displaces(look) || plane.focus_axes != KHAOZ_RENDER_WATER_NO_FOCUS);
}

} // namespace

void water_images::pack(const frame_packet& packet) {
    const auto count = packet.water_planes.size() / sizeof(khaoz_render_water_plane);
    queued = count != 0 || packet.water.parts != 0;
    supported = count != 0 && packet.water.parts == accepted_parts;
    for (std::size_t i = 0; supported && i < count; ++i) {
        const auto plane = read_row<khaoz_render_water_plane>(packet.water_planes, i);
        supported = draws_natively(plane, read_row<khaoz_render_water_look>(packet.water_looks, plane.look));
    }
}

} // namespace khaoz::render
