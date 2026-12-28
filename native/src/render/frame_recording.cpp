#include "frame_recording.hpp"

#include "ambient_occlusion_pass.hpp"
#include "renderer_state.hpp"
#include "temporal_resolve_passes.hpp"

#include <algorithm>
#include <utility>

namespace khaoz::render {
namespace {

// Lets go of what only the sets of a refused record name. Sets that cannot be made now follow with the next record.
void rebind_recorded_rows(renderer_state& renderer, frame_targets& targets,
                          const rigid_binding_table& refused) noexcept {
    try {
        const auto dropped = renderer.rigid.bindings().retired_since(refused);
        if (dropped.empty())
            return;
        targets.passes().release_sets_naming(dropped);
        renderer.assets.ensure_material_sets();
    } catch (...) {
        return;
    }
}

} // namespace

const frame_pipeline& pass_context::pipeline(frame_pipeline_request request, const gfx::pipeline_desc& description,
                                             gfx::layout_handle set_zero) const {
    return pipelines.ensure(renderer.gpu, renderer.programs, renderer.resources, request, description, set_zero);
}

frame_recording::frame_recording(const khaoz_render_renderer_desc& desc, pass_list passes,
                                 std::span<const recorded_diagnostic_reader> readers, recording_calls calls)
    : outputs_(desc), calls_(calls), passes_(std::move(passes)), readers_(readers.begin(), readers.end()),
      keeps_uploads_((desc.flags & KHAOZ_RENDER_RENDERER_KEEPS_UPLOADS) != 0) {}

khaoz_render_record_results frame_recording::record(renderer_state& renderer, const prepared_frame& prepared,
                                                    gfx::command_handle list, gfx::framebuffer_handle target,
                                                    bool measure_timing) {
    const gfx::recorder commands{renderer.gpu.borrow(), list};
    commands.require_recording();
    const asset_store::packet_hold hold{renderer.assets, prepared.newest_asset};
    meshes_.resolve(prepared.images.rigid, renderer.assets);
    auto candidate = targets_;
    auto& targets = candidate.ensure(renderer.gpu, prepared.target_key());
    recorded_frame_diagnostics pending{keeps_uploads_};
    const auto open = [&](const prepared_frame& source) {
        return pass_context{renderer, source, commands, target, outputs_, targets, pipelines_, pending, meshes_};
    };
    // The refusal changes the history validity, its uploads and the attachments, so it is settled before any of them.
    std::optional<prepared_frame> fallback;
    if (calls_.ambient_occlusion != nullptr) {
        auto probe = open(prepared);
        pending.ambient_occlusion_failure = calls_.ambient_occlusion->reserve(probe);
        if (pending.ambient_occlusion_failure) {
            fallback = prepared;
            fallback->drop_ambient_occlusion();
        }
    }
    const auto& frame = fallback ? *fallback : prepared;
    auto history = history_;
    auto temporal = frame.temporal.primary.diagnostics;
    history.prepare(renderer.gpu, frame.temporal, temporal);
    const auto replaced = targets_.replaced_by(targets);
    history.release_sets_naming(replaced);
    record_context context{open(frame), mesh_sets_};
    context.history = &history;
    context.temporal = &temporal;
    // Follows the occlusion refusal, whose outcome the detail of this frame then lowers.
    if (calls_.temporal_resolve != nullptr) {
        pending.history_detail_failure = calls_.temporal_resolve->reserve(context);
        if (pending.history_detail_failure)
            history.drop_detail(temporal);
    }
    auto display = display_;
    display.prepare(renderer.gpu, frame.temporal, temporal.generation);
    display.resources().release_sets_naming(replaced);
    std::optional<motion_images> unreadable;
    const auto* motion = &frame.images.motion;
    if (frame.images.has_motion && motion->reads_history() && temporal.history_valid == 0)
        motion = &unreadable.emplace(motion->without_history());
    temporal.motion_upload_bytes = frame.images.has_motion ? motion->bytes() : 0U;
    temporal.lit_visibility = targets.layout().key().output.lit_visibility ? 1U : 0U;
    pending.temporal = temporal;
    context.display = &display;
    context.motion = motion;
    context.grade = staged_grade(renderer, frame.post);
    std::vector<recording_step> steps;
    steps.reserve(passes_.size());
    for (const auto& pass : passes_)
        steps.push_back({pass->slot(), pass->access(context)});
    recording_timing timing{measure_timing};
    try {
        record_slots(
            steps,
            [&](size_t index) {
                timing.enter(passes_[index]->timing());
                passes_[index]->prepare(context);
            },
            [&] {
                timing.enter(timing_group::none);
                renderer.assets.ensure_material_sets();
                mesh_sets_.resolve(meshes_);
                for (size_t index = 0; index < passes_.size(); ++index) {
                    if (!steps[index].access.active)
                        continue;
                    timing.enter(passes_[index]->timing());
                    passes_[index]->bind_shared_rows(context);
                }
                timing.enter(timing_group::none);
                // The sets of a pass that sits this record out would keep a replaced atlas or buffer alive.
                const auto retired = renderer.rigid.bindings().retired_since(rows_);
                if (!retired.empty())
                    targets.passes().release_sets_naming(retired);
            },
            [&](size_t index) {
                timing.enter(passes_[index]->timing());
                passes_[index]->record(context);
            });
        timing.enter(timing_group::none);
    } catch (...) {
        const auto refused = renderer.rigid.bindings();
        for (const auto& pass : passes_)
            pass->discard();
        rebind_recorded_rows(renderer, targets, refused);
        throw;
    }
    pending.scene_raster_samples = targets.raster_sample_count();
    pending.recorded = true;
    diagnostics_ = std::move(pending);
    for (std::size_t i = 0; i < passes_.size(); ++i)
        if (steps[i].access.active)
            passes_[i]->publish();
    history_ = std::move(history);
    display_ = std::move(display);
    temporal_ = temporal;
    targets_ = std::move(candidate);
    rows_ = renderer.rigid.bindings();
    renderer.grade = context.grade;
    context.result.pass_timings = timing.results();
    return context.result;
}

bool frame_recording::all_passes_have_timing_groups() const noexcept {
    return std::ranges::all_of(passes_, [](const auto& pass) { return pass->timing() != timing_group::none; });
}

void frame_recording::abandon() noexcept {
    for (const auto& pass : passes_)
        pass->abandon();
    display_.abandon();
    history_.abandon();
    targets_.abandon();
    pipelines_.abandon();
}

} // namespace khaoz::render
