#include "silhouette_images.hpp"

#include "khaoz/khaoz_render.h"
#include "packet_rows.hpp"

#include <algorithm>

namespace khaoz::render {

void silhouette_images::pack(std::span<const std::byte> rows, std::span<const float, 16> raster,
                             std::span<const float, 3> origin) {
    const auto count = packet_row_count<khaoz_render_silhouette>(rows);
    slots.clear();
    meshes.clear();
    slots.reserve(count);
    meshes.reserve(count);
    for (std::size_t index = 0; index < count; ++index) {
        const auto row = packet_row<khaoz_render_silhouette>(rows, index);
        meshes.push_back(row.mesh_key);
        auto& slot = slots.emplace_back();
        std::ranges::copy(raster, slot.view_projection.begin());
        std::ranges::copy(row.transform, slot.world.begin());
        for (std::size_t axis = 0; axis < origin.size(); ++axis)
            slot.world[12 + axis] -= origin[axis];
        std::ranges::copy(row.color, slot.color.begin());
        slot.params[0] = row.width;
    }
}

bool silhouette_images::image(uint32_t kind, std::span<const std::byte>& bytes) const noexcept {
    if (kind != KHAOZ_RENDER_IMAGE_SILHOUETTES)
        return false;
    bytes = std::as_bytes(std::span{slots});
    return true;
}

} // namespace khaoz::render
