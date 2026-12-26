#include "lighting_clusters.hpp"

#include "frame_packet.hpp"
#include "water_caustic_images.hpp"
#include "water_rows.hpp"

#include <algorithm>
#include <limits>

namespace khaoz::render {
namespace {

void collect_water(const frame_packet& packet, std::span<const water_caustic_body> caustics,
                   std::vector<water_volume_record>& records) {
    records.clear();
    const auto origin = xyz(packet.view.render_origin);
    const auto count = packet.water_planes.size() / sizeof(khaoz_render_water_plane);
    for (std::size_t i = 0; i < count; ++i) {
        const auto plane = read_water_row<khaoz_render_water_plane>(packet.water_planes, i);
        const auto look = read_water_row<khaoz_render_water_look>(packet.water_looks, plane.look);
        const bool column = lights_column(look);
        if (look.underwater_sunlight == 0 && !column && !throws_caustics(look))
            continue;
        const auto center = xyz(plane.center) - origin;
        const auto& half = plane.half_extents;
        // The shader reads the lowest float as a body without a bottom, so the origin must not move it.
        const float floor = plane.has_floor != 0 ? plane.floor_y - origin[1] : std::numeric_limits<float>::lowest();
        records.push_back({
            .min_x = center[0] - half[0],
            .min_z = center[2] - half[1],
            .max_x = center[0] + half[0],
            .max_z = center[2] + half[1],
            .surface_y = center[1],
            .floor_y = floor,
            .attenuation = xyz(std::span{column ? look.column_extinction : look.absorption}.first<3>()),
            .penumbra = look.underwater_penumbra_per_metre,
        });
        // Both lists are in queue order.
        if (!caustics.empty() && caustics.front().plane == i) {
            // Zero stands for a body without a layer.
            records.back().caustic_layer = static_cast<float>(caustics.front().layer + 1);
            records.back().caustic_depth = caustics.front().depth;
            caustics = caustics.subspan(1);
        }
    }
}

} // namespace

void lighting_clusters::pack(const frame_packet& packet, const water_caustic_images& caustics,
                             point_light_images& lights, std::span<float, 384> model) {
    collect_water(packet, caustics.plan.bodies(), water);
    point_cluster_grid grid;
    const bool prepared =
        (!lights.records.empty() || !water.empty()) && grid.prepare(packet.view, packet.point_cluster_view);
    const auto* camera_grid = prepared ? &grid : nullptr;
    lights.clusters.build(lights.records, camera_grid);
    volumes.build(water, camera_grid);
    caustic_window =
        caustics.plan.bodies().empty() || volumes.image().empty() ? frame_vec4{} : caustics.receiver_window();

    auto depth = lights.clusters.depth();
    auto camera = lights.clusters.camera();
    // Lights that could not be assigned give the grid up. Water below them still needs it.
    if (const auto bodies = volumes.diagnostics().record_count; bodies != 0) {
        depth = grid.depth;
        camera = {grid.forward[0], grid.forward[1], grid.forward[2], static_cast<float>(bodies)};
    }
    std::ranges::copy(depth, model.subspan<328, 4>().begin());
    std::ranges::copy(camera, model.subspan<332, 4>().begin());
}

} // namespace khaoz::render
