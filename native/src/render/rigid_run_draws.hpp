#pragma once

#include "recording_pass.hpp"

#include <cstdint>

namespace khaoz::render {

struct mesh_view;

[[nodiscard]] bool in_main_pass(const packed_rigid_instances& instances, const rigid_run& run) noexcept;

// Draws the stretches of a run that the camera sees and returns their instances. The caller binds the rest.
uint32_t draw_main_pass(pass_context& context, const rigid_run& run, const mesh_view& mesh,
                        gfx::buffer_handle instances);

} // namespace khaoz::render
