#pragma once

#include "types.hpp"

namespace khaoz::render::gfx {

enum class resolve_source_store : uint8_t { discard, preserve };

class recorder {
  public:
    recorder(device_handle device, command_handle commands) noexcept : device_(device), commands_(commands) {}

    void begin() const;
    void end() const;
    void require_recording() const;

    // The ABI sets a full, zero-to-one viewport from the bound framebuffer.
    void set_framebuffer(framebuffer_handle framebuffer, const attachment_stores& stores = {}) const;
    void clear_color(uint32_t index, color value) const;
    void clear_depth(float depth) const;
    void set_scissor(uint32_t index, rect area) const;
    void set_full_scissor() const;
    void set_pipeline(pipeline_handle pipeline) const;
    void set_vertex_buffer(uint32_t slot, buffer_handle buffer, uint32_t offset = 0) const;
    void set_index_buffer(buffer_handle buffer, index_format format, uint32_t offset = 0) const;
    void set_resource_set(uint32_t slot, set_handle set, uint32_t dynamic_offset = 0) const;
    void draw(uint32_t vertex_count, uint32_t instance_count = 1, uint32_t first_vertex = 0,
              uint32_t first_instance = 0) const;
    void draw_indexed(uint32_t index_count, uint32_t instance_count = 1, uint32_t first_index = 0,
                      int32_t vertex_offset = 0, uint32_t first_instance = 0) const;

    void set_compute_pipeline(compute_pipeline_handle pipeline) const;
    void set_compute_set(uint32_t slot, set_handle set) const;
    void dispatch(uint32_t groups_x, uint32_t groups_y, uint32_t groups_z) const;

    void update_buffer(buffer_handle buffer, uint32_t offset, std::span<const std::byte> data) const;
    void generate_mipmaps(texture_handle texture) const;
    void copy_texture(texture_handle source, texture_handle target, const texture_copy* region = nullptr) const;
    void resolve_texture(texture_handle source, texture_handle target, resolve_source_store source_store) const;

  private:
    device_handle device_;
    command_handle commands_;
};

} // namespace khaoz::render::gfx
