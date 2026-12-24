#include "lighting_clusters.hpp"

#include "frame_packet.hpp"

#include <algorithm>

namespace khaoz::render {

void lighting_clusters::pack(const frame_packet& packet, point_light_images& lights, std::span<float, 384> model) {
    point_cluster_grid grid;
    const bool prepared = !lights.records.empty() && grid.prepare(packet.view, packet.point_cluster_view);
    lights.clusters.build(lights.records, prepared ? &grid : nullptr);
    std::ranges::copy(lights.clusters.depth(), model.subspan<328, 4>().begin());
    std::ranges::copy(lights.clusters.camera(), model.subspan<332, 4>().begin());
}

} // namespace khaoz::render
