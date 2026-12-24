#pragma once

#include "argument_bindings.hpp"
#include "pipeline.hpp"
#include "render_pass.hpp"

namespace khaoz::metal {

struct recording;
class device;

struct geometry_binding {
    khaoz_gpu_handle handle;
    std::shared_ptr<buffer> data;
    uint32_t offset;
};

struct index_binding {
    geometry_binding buffer;
    uint32_t width;
};

class render_recording {
  public:
    render_pass pass;
    void bind_pipeline(std::shared_ptr<const graphics_pipeline> pipeline);
    void bind_set(uint32_t slot, set_binding set, uniform_segment segment);
    void bind_vertex(uint32_t slot, geometry_binding buffer);
    void bind_index(index_binding index);
    void draw(device& device, recording& work, const khaoz_gpu_draw_desc& request);
    void draw_indexed(device& device, recording& work, const khaoz_gpu_draw_indexed_desc& request);

  private:
    struct instance_range {
        uint32_t count;
        uint32_t first;
    };

    // The part of the bound buffer that the recording's use list already holds.
    struct draw_use {
        buffer_use use;
        byte_range* listed;
    };

    struct index_use {
        const geometry_binding* buffer;
        byte_range window;
    };

    MTL::RenderCommandEncoder* prepare(device& device, recording& work, instance_range instances, uint64_t last_vertex,
                                       std::optional<index_use> indices);
    void list_set_uses(uint32_t segment, bool checked);
    void list_vertex_uses(instance_range instances, uint64_t last_vertex, bool indexed);
    void apply_pipeline(MTL::RenderCommandEncoder& encoder) const;
    void apply_arguments(MTL::RenderCommandEncoder& encoder, uint32_t segment) const;

    std::shared_ptr<const graphics_pipeline> pipeline_;
    argument_sets sets_;
    std::array<std::optional<geometry_binding>, buffer_argument_limit> vertices_;
    std::optional<index_binding> index_;
    std::array<byte_range, buffer_argument_limit> listed_vertices_{};
    byte_range listed_indices_{};
    std::vector<draw_use> draw_uses_;
    uint64_t emitted_epoch_{};
    uint64_t checked_cpu_accesses_{};
    MTL::ScissorRect emitted_scissor_{};
    uint32_t dirty_vertices_{};
    bool pipeline_dirty_{};
};

} // namespace khaoz::metal
