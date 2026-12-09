#include "frame_recording.hpp"

#include "p1_recording_passes.hpp"
#include "p4_output_passes.hpp"

namespace khaoz::render {
namespace {

pass_list production_passes() {
    pass_list passes;
    auto upload = std::make_unique<p1_frame_upload>();
    const auto& buffers = *upload;
    passes.push_back(std::move(upload));
    passes.push_back(std::make_unique<p1_opaque>(buffers));
    passes.push_back(std::make_unique<p4_scene_resolve>(scene_resolve_stage::blob_depth));
    passes.push_back(std::make_unique<p4_scene_resolve>(scene_resolve_stage::depth_normal));
    passes.push_back(std::make_unique<p1_starfield>());
    passes.push_back(std::make_unique<p4_scene_resolve>(scene_resolve_stage::color));
    passes.push_back(std::make_unique<p1_tonemap>(buffers));
    passes.push_back(std::make_unique<p1_edge>(buffers));
    passes.push_back(std::make_unique<p4_downsample>());
    passes.push_back(std::make_unique<p1_blit>(buffers));
    passes.push_back(std::make_unique<p1_lines>());
    return passes;
}

} // namespace

frame_recording::frame_recording(const khaoz_render_renderer_desc& desc)
    : frame_recording(desc, production_passes(), recorded_diagnostics_readers) {}

} // namespace khaoz::render
