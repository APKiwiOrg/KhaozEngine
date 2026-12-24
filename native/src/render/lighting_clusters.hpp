#pragma once

#include "point_light_images.hpp"

#include <span>

namespace khaoz::render {

struct frame_packet;

// Bins the lights into one camera grid per frame and writes the words by which a fragment finds its cluster.
struct lighting_clusters {
    static void pack(const frame_packet& packet, point_light_images& lights, std::span<float, 384> model);
};

} // namespace khaoz::render
