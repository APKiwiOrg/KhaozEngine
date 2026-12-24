#include "point_light_pass.hpp"

#include "point_shadow_pass.hpp"
#include "renderer_state.hpp"

#include <algorithm>

namespace khaoz::render {

void point_light_pass::prepare(pass_context& context) {
    const auto count = static_cast<uint32_t>(context.frame.images.point_lights.records.size());
    if (count <= capacity_)
        return;

    constexpr uint32_t stride = sizeof(point_light_image);
    auto next = capacity_;
    while (next < count)
        next = static_cast<uint32_t>(std::min(uint64_t{next} * 2, uint64_t{UINT32_MAX / stride}));

    const auto bytes = next * stride;
    auto& rigid = context.renderer.rigid;
    lights_ = context.renderer.gpu.create_buffer(bytes, gfx::buffer_usage::structured_read);
    rigid.bindings().publish(rigid_binding_owner::point_lights, 1, {lights_.borrow().id(), 0, bytes});
    capacity_ = next;
}

void point_light_pass::record(pass_context& context) {
    const auto& points = context.frame.images.point_lights;
    const auto& lighting = context.frame.images.lighting;
    const auto& volumes = lighting.volumes;
    const auto water = context.renderer.rigid.water_volumes();
    if (!volumes.image().empty())
        context.commands.update_buffer(water, 0, std::as_bytes(volumes.image()));
    // A lit shader reads the window only for a record with a layer, so a frame without one may leave old words.
    if (lighting.caustic_window[3] > 0.0F)
        context.commands.update_buffer(water, water_volume_clusters::window_offset,
                                       std::as_bytes(std::span{lighting.caustic_window}));
    if (!points.records.empty()) {
        const auto& commands = context.commands;
        commands.update_buffer(context.renderer.rigid.point_clusters(), 0, std::as_bytes(points.clusters.image()));
        const auto buffer =
            lights_.borrow().id() != 0 ? lights_.borrow() : context.renderer.rigid.initial_point_lights();
        const auto shadowed = shadows_ != nullptr ? shadows_->light_records() : std::span<const point_light_image>{};
        const auto records = shadowed.empty() ? std::span<const point_light_image>{points.records} : shadowed;
        commands.update_buffer(buffer, 0, std::as_bytes(records));
    }
    context.diagnostics.publish(KHAOZ_RENDER_DIAGNOSTIC_POINT_CLUSTERS,
                                std::as_bytes(std::span{&points.clusters.diagnostics(), 1}));
    context.diagnostics.publish(KHAOZ_RENDER_DIAGNOSTIC_WATER_VOLUMES,
                                std::as_bytes(std::span{&volumes.diagnostics(), 1}));
}

} // namespace khaoz::render
