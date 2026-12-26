#include "water_bounded_images.hpp"

#include "khaoz/khaoz_render.h"
#include "packet_rows.hpp"

#include <algorithm>

namespace khaoz::render {

void bounded_water_images::pack(std::span<const std::byte> rows) {
    const auto count = packet_row_count<khaoz_render_water_surface>(rows);
    transforms.assign(count, {});
    meshes.clear();
    for (std::size_t index = 0; index < count; ++index) {
        const auto row = packet_row<khaoz_render_water_surface>(rows, index);
        std::ranges::copy(row.local_to_render, transforms[index].local_to_render.begin());
        std::ranges::copy(row.render_to_local, transforms[index].render_to_local.begin());
        meshes.push_back(row.mesh_key);
    }
}

bool bounded_water_images::image(uint32_t kind, std::span<const std::byte>& bytes) const noexcept {
    if (kind != KHAOZ_RENDER_IMAGE_WATER_SURFACE_TRANSFORMS)
        return false;
    bytes = std::as_bytes(std::span{transforms});
    return true;
}

} // namespace khaoz::render
