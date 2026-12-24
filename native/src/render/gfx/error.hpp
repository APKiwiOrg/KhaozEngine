#pragma once

#include "khaoz/khaoz_gpu.h"

#include <cstdint>
#include <exception>

namespace khaoz::render::gfx {

enum class operation : uint8_t {
    create_buffer,
    create_texture,
    create_sampler,
    create_program,
    create_layout,
    create_set,
    create_pipeline,
    create_framebuffer,
    create_commands,
    create_fence,
    destroy_resource,
    upload_buffer,
    upload_texture,
    begin,
    end,
    require_recording,
    set_framebuffer,
    clear_color,
    clear_depth,
    set_scissor,
    set_full_scissor,
    set_pipeline,
    set_vertex_buffer,
    set_index_buffer,
    set_resource_set,
    draw,
    draw_indexed,
    update_buffer,
    generate_mipmaps,
    copy_texture,
    submit,
    fence_signaled,
    reset_fence,
    wait_device,
    frame_boundary,
    map_texture,
    unmap_texture,
    describe_device,
    resolve_texture,
    set_compute_pipeline,
    set_compute_set,
    dispatch,
    copy_buffer,
    map_buffer,
    unmap_buffer
};

class error final : public std::exception {
  public:
    error(operation action, khaoz_status status, khaoz_gpu_refusal refusal) noexcept
        : action(action), status(status), refusal(refusal) {}

    [[nodiscard]] const char* what() const noexcept override { return "Native renderer graphics operation refused"; }

    const operation action;
    const khaoz_status status;
    const khaoz_gpu_refusal refusal;
};

} // namespace khaoz::render::gfx
