#include "frame_recording.hpp"

#include "renderer_state.hpp"

#include <utility>

namespace khaoz::render {

const frame_pipeline& pass_context::pipeline(frame_pipeline_request request, const gfx::pipeline_desc& description,
                                             gfx::layout_handle set_zero) const {
    return pipelines.ensure(renderer.gpu, renderer.programs, renderer.resources, request, description, set_zero);
}

frame_recording::frame_recording(const khaoz_render_renderer_desc& desc, pass_list passes,
                                 std::span<const recorded_diagnostic_reader> readers)
    : outputs_(desc), passes_(std::move(passes)), readers_(readers.begin(), readers.end()) {}

khaoz_render_record_results frame_recording::record(renderer_state& renderer, const prepared_frame& frame,
                                                    gfx::command_handle list, gfx::framebuffer_handle target) {
    const gfx::recorder commands{renderer.gpu.borrow(), list};
    commands.require_recording();
    auto candidate = targets_;
    auto& targets = candidate.ensure(renderer.gpu, frame.target_key());
    recorded_frame_diagnostics pending;
    pass_context context{renderer, frame, commands, target, outputs_, targets, pipelines_, pending};

    std::vector<recording_step> steps;
    steps.reserve(passes_.size());
    for (const auto& pass : passes_)
        steps.push_back({pass->slot(), pass->access(context)});
    try {
        record_slots(
            steps, [&](size_t index) { passes_[index]->prepare(context); },
            [&] { renderer.assets.ensure_material_sets(); }, [&](size_t index) { passes_[index]->record(context); });
    } catch (...) {
        for (const auto& pass : passes_)
            pass->discard();
        throw;
    }
    pending.scene_raster_samples = targets.raster_sample_count();
    pending.recorded = true;
    diagnostics_ = std::move(pending);
    for (std::size_t i = 0; i < passes_.size(); ++i)
        if (steps[i].access.active)
            passes_[i]->publish();
    targets_ = std::move(candidate);
    return context.result;
}

void frame_recording::abandon() noexcept {
    for (const auto& pass : passes_)
        pass->abandon();
    targets_.abandon();
    pipelines_.abandon();
}

} // namespace khaoz::render
