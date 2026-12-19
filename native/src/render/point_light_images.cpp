#include "point_light_images.hpp"

#include <algorithm>
#include <array>
#include <cstring>

namespace khaoz::render {
namespace {

point_light_image pack_light(const khaoz_render_point_light& light, const khaoz_render_frame_view& view) noexcept {
    point_light_image image;
    std::ranges::copy(light.position_radius, image.position_radius.begin());
    std::ranges::copy(light.color_intensity, image.color_intensity.begin());
    constexpr std::size_t axes = 3;
    const std::array anchor{light.anchor_x, light.anchor_y, light.anchor_z};
    const bool anchored = (light.flags & KHAOZ_RENDER_POINT_LIGHT_ANCHORED) != 0;
    for (std::size_t axis = 0; axis < axes; ++axis) {
        auto& coordinate = image.position_radius[axis];
        const float origin = view.render_origin[axis];
        coordinate = anchored ? anchor_relative(anchor[axis], origin, coordinate) : coordinate - origin;
    }
    return image;
}

} // namespace

void point_light_images::pack(std::span<const std::byte> input, const khaoz_render_point_cluster_view& cluster_view,
                              const khaoz_render_frame_view& view, std::span<float, 384> model, bool collect_shadows) {
    constexpr auto stride = sizeof(khaoz_render_point_light);
    const auto count = input.size() / stride;
    records.resize(count);
    fused = cluster_view.fused_transforms != 0;
    requests.clear();
    for (std::size_t i = 0; i < count; ++i) {
        khaoz_render_point_light light{};
        std::memcpy(&light, input.subspan(i * stride, stride).data(), stride);
        records[i] = pack_light(light, view);
        if (collect_shadows && light.shadow_mode != KHAOZ_RENDER_POINT_SHADOW_NONE)
            requests.push_back({static_cast<uint32_t>(i), light});
    }

    model[29] = static_cast<float>(count);
    constexpr std::size_t mirror_count = 16;
    for (std::size_t i = 0; i < std::min(count, mirror_count); ++i) {
        std::ranges::copy(records[i].position_radius, model.subspan(44 + i * 4, 4).begin());
        std::ranges::copy(records[i].color_intensity, model.subspan(108 + i * 4, 4).begin());
    }

    clusters.build(records, view, cluster_view);
    std::ranges::copy(clusters.depth(), model.subspan<328, 4>().begin());
    std::ranges::copy(clusters.camera(), model.subspan<332, 4>().begin());
}

} // namespace khaoz::render
