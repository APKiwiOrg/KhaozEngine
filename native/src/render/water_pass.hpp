#pragma once

#include "p1_recording_passes.hpp"
#include "staged_buffer.hpp"
#include "water_clipmap_buffers.hpp"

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
    void publish() noexcept override;
    void discard() noexcept override;
    void abandon() noexcept override;

  private:
    struct surface_program {
        std::string_view id;
        const frame_pipeline* pipeline{};
        gfx::set_handle set{};
    };

    [[nodiscard]] const surface_program& program(water_route route) const noexcept {
        return route == water_route::clipmap ? rings_ : surface_;
    }
    void ensure_buffers(gfx::device gpu, const water_images& water);
    void release_unread_fields(pass_resources& sets) const;
    void bind_geometry(const gfx::recorder& commands, water_route route) const;
    void draw_geometry(const gfx::recorder& commands, const water_images& water, const water_draw& draw) const;

    staged_buffer slots_{{sizeof(water_slot), 1, gfx::buffer_usage::uniform}};
    p1_vertex_buffer quads_{water_quad_vertices * sizeof(frame_vec3), 4};
    p1_vertex_buffer grids_{KHAOZ_RENDER_WATER_GRID_SLICE_BYTES, 1};
    gfx::owned_handle<gfx::object_kind::buffer> quad_indices_;
    gfx::owned_handle<gfx::object_kind::buffer> grid_indices_;
    water_clipmap_buffers clipmap_;
    water_neutral_resources neutral_;
    surface_program surface_{"water.surface"};
    surface_program rings_{"water.clipmap"};
    // Textures of water fields: those the recorded sets may name, and those the sets of this record do.
    std::vector<uint64_t> recorded_fields_;
    std::vector<uint64_t> fields_;
    gfx::framebuffer_handle framebuffer_;
};

} // namespace khaoz::render
