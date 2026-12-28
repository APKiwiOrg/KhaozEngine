#pragma once

#include "recording_pass.hpp"

#include <cstdint>

namespace khaoz::render {

struct recording_mesh;

class rigid_geometry_binding {
  public:
    void bind(const gfx::recorder& commands, const recording_mesh& mesh);

  private:
    gfx::buffer_handle vertex_;
    gfx::buffer_handle index_;
    gfx::index_format format_{};
};

[[nodiscard]] bool in_main_pass(const packed_rigid_instances& instances, const rigid_run& run) noexcept;

// Draws the stretches of a run that the camera sees and returns their instances. The caller binds the rest.
uint32_t draw_main_pass(pass_context& context, const rigid_run& run, const recording_mesh& mesh);

} // namespace khaoz::render
