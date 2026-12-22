#pragma once

#include "asset_store.hpp"
#include "frame_recording.hpp"
#include "grade_request.hpp"
#include "post_filter_images.hpp"

namespace khaoz::render {

struct renderer_state {
    gfx::device gpu;
    resource_registry resources{gpu};
    program_table programs;
    rigid_resources rigid{gpu, resources};
    asset_store assets{gpu, programs, rigid};
    frame_recording recording;
    grade_request_state grade;

    explicit renderer_state(const khaoz_render_renderer_desc& desc)
        : gpu(gfx::device_handle{desc.device}),
          programs(gpu, resources,
                   desc.backend == KHAOZ_GPU_BACKEND_METAL ? gfx::payload_kind::msl : gfx::payload_kind::spirv),
          recording(desc) {}
};

// The grade a packet asks for, with the recorded failure only while it asks for the same registered look again.
[[nodiscard]] inline grade_request_state staged_grade(const renderer_state& renderer,
                                                      const khaoz_render_post_settings& post) noexcept {
    grade_request_state request;
    request.look_key = requests_color_grade(post) ? post.grade_look_key : 0;
    request.look = renderer.assets.grade_look(request.look_key);
    if (renderer.grade.look_key == request.look_key && renderer.grade.look == request.look)
        request.failure = renderer.grade.failure;
    return request;
}

khaoz_status resolve_renderer(khaoz_renderer_token renderer, renderer_state*& state, khaoz_render_refusal* refusal);

} // namespace khaoz::render
