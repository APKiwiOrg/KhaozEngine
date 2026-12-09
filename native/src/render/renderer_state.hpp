#pragma once

#include "asset_store.hpp"
#include "frame_recording.hpp"
#include "recorded_frame_diagnostics.hpp"

namespace khaoz::render {

struct renderer_state {
    gfx::device gpu;
    resource_registry resources{gpu};
    program_table programs;
    rigid_resources rigid{gpu, resources};
    asset_store assets{gpu, programs, rigid};
    frame_recording recording;
    recorded_frame_diagnostics diagnostics;

    explicit renderer_state(const khaoz_render_renderer_desc& desc)
        : gpu(gfx::device_handle{desc.device}),
          programs(gpu, resources,
                   desc.backend == KHAOZ_GPU_BACKEND_METAL ? gfx::payload_kind::msl : gfx::payload_kind::spirv),
          recording(desc) {}
};

khaoz_status resolve_renderer(khaoz_renderer_token renderer, renderer_state*& state, khaoz_render_refusal* refusal);

} // namespace khaoz::render
