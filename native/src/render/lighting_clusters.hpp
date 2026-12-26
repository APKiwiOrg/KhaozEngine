#pragma once

#include "point_light_images.hpp"
#include "water_volume_clusters.hpp"

#include <span>
#include <vector>

namespace khaoz::render {

struct frame_packet;
struct water_caustic_images;

// Bins the lights and the water bodies of a frame into one camera grid, and writes the words by which a fragment
// finds its cluster.
struct lighting_clusters {
    std::vector<water_volume_record> water;
    water_volume_clusters volumes;
    // What the receivers read about the caustic atlas, all zero while no body with a record throws caustics.
    frame_vec4 caustic_window{};

    // The caustics are those of the same packet.
    void pack(const frame_packet& packet, const water_caustic_images& caustics, point_light_images& lights,
              std::span<float, 384> model);
};

} // namespace khaoz::render
