#pragma once

#include "p1_recording_passes.hpp"
#include "staged_buffer.hpp"
#include "water_bounded_draws.hpp"
#include "water_clipmap_buffers.hpp"
#include "water_ocean_pass.hpp"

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
    explicit water_pass(const water_ocean_pass& ocean)
        : recording_pass(recording_slot::after_opaque, timing_group::transparents), ocean_(ocean) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void bind_shared_rows(pass_context& context) override;
    void record(record_context& context) override;
    void publish() noexcept override;
    void discard() noexcept override;
    void abandon() noexcept override;

  private:
    using set_rows = std::array<gfx::resource_binding, 17>;

    struct surface_program {
        std::string_view id;
        const frame_pipeline* pipeline{};
    };

    // Each grid has a program that reads scene depth or a lattice of bed depths, and one that reads triangles.
    [[nodiscard]] static std::size_t program_of(const water_draw& draw) noexcept {
        return (draw.route == water_route::clipmap ? 2U : 0U) + (draw.triangles ? 1U : 0U);
    }
    void ensure_buffers(pass_context& context, const water_images& water);
    void read_fields(pass_context& context);
    [[nodiscard]] set_rows shared_rows(const pass_context& context) const;
    void bind_geometry(const gfx::recorder& commands, water_route route) const;
    void draw_geometry(const gfx::recorder& commands, const water_images& water, const water_draw& draw) const;

    const water_ocean_pass& ocean_;
    staged_buffer slots_{{sizeof(water_slot), 1, gfx::buffer_usage::uniform}};
    p1_vertex_buffer quads_{water_quad_vertices * sizeof(frame_vec3), 4};
    p1_vertex_buffer grids_{KHAOZ_RENDER_WATER_GRID_SLICE_BYTES, 1};
    gfx::owned_handle<gfx::object_kind::buffer> quad_indices_;
    gfx::owned_handle<gfx::object_kind::buffer> grid_indices_;
    water_clipmap_buffers clipmap_;
    water_neutral_resources neutral_;
    bounded_water_draws bounded_;
    std::array<surface_program, 5> programs_{
        {{"water.surface"}, {"water.triangle"}, {"water.clipmap"}, {"water.clipmap-triangle"}, {"water.bounded"}}};
    gfx::set_handle bounded_set_;
    // The set of each draw, empty when its optics field was unpublished after the frame was prepared.
    std::vector<gfx::set_handle> sets_;
    // Water fields and domains: those the recorded sets may name, and those the sets of this record do.
    std::vector<uint64_t> recorded_fields_;
    std::vector<uint64_t> fields_;
    gfx::framebuffer_handle framebuffer_;
};

} // namespace khaoz::render
