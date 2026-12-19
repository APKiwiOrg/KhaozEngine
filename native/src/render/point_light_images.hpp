#pragma once

#include "point_light_clusters.hpp"

#include <cstddef>
#include <cstdint>
#include <span>
#include <vector>

namespace khaoz::render {

inline constexpr uint32_t maximum_point_lights = UINT32_MAX / sizeof(khaoz_render_point_light);

struct point_shadow_source {
    uint32_t index;
    khaoz_render_point_light light;
};

struct point_light_images {
    std::vector<point_light_image> records;
    point_light_clusters clusters;
    std::vector<point_shadow_source> requests;
    bool fused{};

    void pack(std::span<const std::byte> input, const khaoz_render_point_cluster_view& cluster_view,
              const khaoz_render_frame_view& view, std::span<float, 384> model, bool collect_shadows);
};

} // namespace khaoz::render
