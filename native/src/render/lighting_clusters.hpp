#pragma once

#include "point_light_images.hpp"
#include "water_volume_clusters.hpp"

#include <span>
#include <vector>

namespace khaoz::render {

struct frame_packet;

// Bins the lights and the water bodies of a frame into one camera grid, and writes the words by which a fragment
// finds its cluster.
struct lighting_clusters {
    std::vector<water_volume_record> water;
    water_volume_clusters volumes;

    void pack(const frame_packet& packet, point_light_images& lights, std::span<float, 384> model);
};

} // namespace khaoz::render
