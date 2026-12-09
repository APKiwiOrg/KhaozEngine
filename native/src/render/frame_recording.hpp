#pragma once

#include "frame_packet.hpp"
#include "frame_pipelines.hpp"
#include "frame_targets.hpp"

namespace khaoz::render {

struct renderer_state;

class frame_recording {
  public:
    explicit frame_recording(const khaoz_render_renderer_desc& desc) : outputs_(desc) {}

    khaoz_render_record_results record(renderer_state& renderer, const prepared_frame& frame,
                                       gfx::command_handle commands, gfx::framebuffer_handle target);
    void abandon() noexcept;

  private:
    using buffer = gfx::owned_handle<gfx::object_kind::buffer>;
    using set = gfx::owned_handle<gfx::object_kind::resource_set>;

    struct vertex_buffer {
        uint32_t stride;
        uint32_t minimum;
        buffer storage{};
        uint32_t capacity{};
        void ensure(gfx::device gpu, uint32_t count);
    };

    struct pass_resources {
        const frame_targets& targets;
        const frame_pipeline& rigid;
        const frame_pipeline& tone;
        const frame_pipeline& edge;
        const frame_pipeline& blit;
        const frame_pipeline* starfield;
        const frame_pipeline* lines;
    };

    struct pass_context;

    pass_resources ensure(renderer_state& renderer, const prepared_frame& frame);
    void draw_rigid(const renderer_state& renderer, const gfx::recorder& commands,
                    const packed_rigid_instances& instances, khaoz_render_record_results& result) const;

    frame_outputs outputs_;
    frame_pipeline_cache pipelines_;
    buffer starfield_uniform_;
    buffer tone_uniform_;
    buffer edge_uniform_;
    buffer blit_uniform_;
    buffer line_uniform_;
    vertex_buffer instance_vertices_{sizeof(rigid_image), 64};
    vertex_buffer line_vertices_{sizeof(khaoz_render_line_vertex), 256};
    set starfield_set_;
    set line_set_;
    frame_target_cache targets_;
};

} // namespace khaoz::render
