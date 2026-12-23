#pragma once

#include "p1_recording_passes.hpp"

namespace khaoz::render {

// What the surface set binds for the parts of water that are off.
struct water_neutral_resources {
    gfx::owned_handle<gfx::object_kind::texture> field;
    gfx::owned_handle<gfx::object_kind::texture> ocean;
    gfx::owned_handle<gfx::object_kind::texture> color;
    gfx::owned_handle<gfx::object_kind::sampler> linear_clamp;
    gfx::owned_handle<gfx::object_kind::sampler> point_clamp;

    void ensure(gfx::device gpu);
    void abandon() noexcept;
};

class water_pass final : public recording_pass {
  public:
    water_pass() : recording_pass(recording_slot::after_opaque) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void bind_shared_rows(pass_context& context) override;
    void record(pass_context& context) override;
    void abandon() noexcept override;

  private:
    void ensure_buffers(gfx::device gpu, const water_images& water);

    gfx::owned_handle<gfx::object_kind::buffer> slots_;
    uint32_t slot_capacity_{};
    p1_vertex_buffer quads_{water_quad_vertices * sizeof(frame_vec3), 4};
    p1_vertex_buffer grids_{KHAOZ_RENDER_WATER_GRID_SLICE_BYTES, 1};
    gfx::owned_handle<gfx::object_kind::buffer> quad_indices_;
    gfx::owned_handle<gfx::object_kind::buffer> grid_indices_;
    water_neutral_resources neutral_;
    const frame_pipeline* pipeline_{};
    gfx::framebuffer_handle framebuffer_;
    gfx::set_handle set_;
};

} // namespace khaoz::render
