#include "recorder.hpp"
#include "gpu_call.hpp"

namespace khaoz::render::gfx {

using detail::checked;
using detail::count;
using detail::value;

void recorder::begin() const { checked(operation::begin, khaoz_gpu_commands_begin, device_.id(), commands_.id()); }

void recorder::end() const { checked(operation::end, khaoz_gpu_commands_end, device_.id(), commands_.id()); }

void recorder::require_recording() const {
    checked(operation::require_recording, khaoz_gpu_commands_require_recording, device_.id(), commands_.id());
}

void recorder::set_framebuffer(framebuffer_handle framebuffer, const attachment_stores& stores) const {
    const khaoz_gpu_attachment_store_desc wire{sizeof(wire), KHAOZ_GPU_DESCRIPTOR_VERSION, stores.discard_colors,
                                               stores.discard_depth, stores.discard_stencil};
    checked(operation::set_framebuffer, khaoz_gpu_commands_set_framebuffer, device_.id(), commands_.id(),
            framebuffer.id(), &wire);
}

void recorder::clear_color(uint32_t index, color value) const {
    const khaoz_gpu_color_clear_desc wire{
        sizeof(wire), KHAOZ_GPU_DESCRIPTOR_VERSION, index, value[0], value[1], value[2], value[3]};
    checked(operation::clear_color, khaoz_gpu_commands_clear_color, device_.id(), commands_.id(), &wire);
}

void recorder::clear_depth(float depth) const {
    checked(operation::clear_depth, khaoz_gpu_commands_clear_depth, device_.id(), commands_.id(), depth);
}

void recorder::set_scissor(uint32_t index, rect area) const {
    const khaoz_gpu_scissor_desc wire{sizeof(wire), KHAOZ_GPU_DESCRIPTOR_VERSION, index, area.x, area.y, area.width,
                                      area.height};
    checked(operation::set_scissor, khaoz_gpu_commands_set_scissor, device_.id(), commands_.id(), &wire);
}

void recorder::set_full_scissor() const {
    checked(operation::set_full_scissor, khaoz_gpu_commands_set_full_scissor, device_.id(), commands_.id());
}

void recorder::set_pipeline(pipeline_handle pipeline) const {
    checked(operation::set_pipeline, khaoz_gpu_commands_set_pipeline, device_.id(), commands_.id(), pipeline.id());
}

void recorder::set_vertex_buffer(uint32_t slot, buffer_handle buffer, uint32_t offset) const {
    checked(operation::set_vertex_buffer, khaoz_gpu_commands_set_vertex_buffer, device_.id(), commands_.id(),
            buffer.id(), slot, offset);
}

void recorder::set_index_buffer(buffer_handle buffer, index_format format, uint32_t offset) const {
    checked(operation::set_index_buffer, khaoz_gpu_commands_set_index_buffer, device_.id(), commands_.id(), buffer.id(),
            value(format), offset);
}

void recorder::set_resource_set(uint32_t slot, set_handle set, uint32_t dynamic_offset) const {
    checked(operation::set_resource_set, khaoz_gpu_commands_set_graphics_resource_set, device_.id(), commands_.id(),
            set.id(), slot, dynamic_offset);
}

void recorder::draw(uint32_t vertex_count, uint32_t instance_count, uint32_t first_vertex,
                    uint32_t first_instance) const {
    const khaoz_gpu_draw_desc wire{
        sizeof(wire), KHAOZ_GPU_DESCRIPTOR_VERSION, vertex_count, instance_count, first_vertex, first_instance};
    checked(operation::draw, khaoz_gpu_commands_draw, device_.id(), commands_.id(), &wire);
}

void recorder::draw_indexed(uint32_t index_count, uint32_t instance_count, uint32_t first_index, int32_t vertex_offset,
                            uint32_t first_instance) const {
    const khaoz_gpu_draw_indexed_desc wire{
        sizeof(wire),  KHAOZ_GPU_DESCRIPTOR_VERSION, index_count, instance_count, first_index, vertex_offset,
        first_instance};
    checked(operation::draw_indexed, khaoz_gpu_commands_draw_indexed, device_.id(), commands_.id(), &wire);
}

void recorder::set_compute_pipeline(compute_pipeline_handle pipeline) const {
    checked(operation::set_compute_pipeline, khaoz_gpu_commands_set_compute_pipeline, device_.id(), commands_.id(),
            pipeline.id());
}

void recorder::set_compute_set(uint32_t slot, set_handle set) const {
    checked(operation::set_compute_set, khaoz_gpu_commands_set_compute_resource_set, device_.id(), commands_.id(),
            set.id(), slot, 0U);
}

void recorder::dispatch(uint32_t groups_x, uint32_t groups_y, uint32_t groups_z) const {
    const khaoz_gpu_dispatch_desc wire{sizeof(wire), KHAOZ_GPU_DESCRIPTOR_VERSION, groups_x, groups_y, groups_z};
    checked(operation::dispatch, khaoz_gpu_commands_dispatch, device_.id(), commands_.id(), &wire);
}

void recorder::update_buffer(buffer_handle buffer, uint32_t offset, std::span<const std::byte> data) const {
    checked(operation::update_buffer, khaoz_gpu_commands_update_buffer, device_.id(), commands_.id(), buffer.id(),
            offset, data.data(), count(data.size()));
}

void recorder::generate_mipmaps(texture_handle texture) const {
    checked(operation::generate_mipmaps, khaoz_gpu_commands_generate_mipmaps, device_.id(), commands_.id(),
            texture.id());
}

void recorder::copy_texture(texture_handle source, texture_handle target, const texture_copy* region) const {
    khaoz_gpu_texture_copy_desc wire{};
    if (region != nullptr) {
        wire = {sizeof(wire),       KHAOZ_GPU_DESCRIPTOR_VERSION, region->source_mip, region->source_layer,
                region->target_mip, region->target_layer,         region->width,      region->height};
    }
    checked(operation::copy_texture, khaoz_gpu_commands_copy_texture, device_.id(), commands_.id(), source.id(),
            target.id(), region != nullptr ? &wire : nullptr);
}

void recorder::resolve_texture(texture_handle source, texture_handle target, resolve_source_store source_store) const {
    const khaoz_gpu_texture_resolve_desc wire{sizeof(wire), KHAOZ_GPU_DESCRIPTOR_VERSION, source.id(), target.id(),
                                              source_store == resolve_source_store::preserve ? 1U : 0U};
    checked(operation::resolve_texture, khaoz_gpu_commands_resolve_texture, device_.id(), commands_.id(), &wire);
}

} // namespace khaoz::render::gfx
