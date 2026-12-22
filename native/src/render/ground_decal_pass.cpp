#include "ground_decal_pass.hpp"

#include "ambient_occlusion_pass.hpp"
#include "p4_environment_passes.hpp"
#include "p4_output_passes.hpp"
#include "renderer_state.hpp"

#include <utility>

namespace khaoz::render {
namespace {

using binding = gfx::resource_binding;
using enum frame_target;

constexpr std::string_view decal_program = "decal.ground";
constexpr std::array decal_targets{recording_target{normal}, recording_target{color}, recording_target{depth},
                                   recording_target{depth_color}, atmosphere_sky_view_target[0]};
constexpr std::array ms_decal_targets{decal_targets[0], ms_scene_color, decal_targets[2], decal_targets[3],
                                      decal_targets[4]};

constexpr std::array ambient_blob_reads{ambient_diffuse_target, decal_targets[1], decal_targets[2], decal_targets[3],
                                        decal_targets[4]};
constexpr std::array ambient_blob_writes{decal_targets[1], ambient_diffuse_target};

constexpr std::array decal_stream{gfx::vertex_stream{sizeof(decal_instance), 1}};
constexpr auto decal_attributes = [] {
    constexpr uint32_t stride = sizeof(frame_vec4);
    std::array<gfx::vertex_attribute, sizeof(decal_instance) / stride> attributes{};
    uint32_t offset = 0;
    for (auto& attribute : attributes) {
        attribute = {0, offset, gfx::vertex_format::float4};
        offset += stride;
    }
    return attributes;
}();

constexpr std::array decal_layout = [] {
    using enum gfx::resource_kind;
    constexpr auto stage = gfx::shader_stage::fragment;
    return std::array{gfx::layout_element{sampled_texture, stage},
                      gfx::layout_element{sampler, stage},
                      gfx::layout_element{uniform_buffer, stage, true},
                      gfx::layout_element{sampled_texture, stage},
                      gfx::layout_element{uniform_buffer, stage},
                      gfx::layout_element{sampled_texture, stage},
                      gfx::layout_element{sampler, stage}};
}();

std::size_t pipeline_slot(const decal_run& run) noexcept {
    return (run.background ? 2U : 0U) + (run.blend == KHAOZ_RENDER_DECAL_ADDITIVE ? 1U : 0U);
}

bool attenuates_ambient(const pass_context& context, decal_stage stage) noexcept {
    return stage == decal_stage::blob_shadows && context.frame.images.ambient_occlusion.requested;
}

const frame_pipeline& decal_pipeline(pass_context& context, const decal_run& run, gfx::layout_handle set_zero,
                                     bool attenuates) {
    const auto layout = opaque_layout(context);
    constexpr std::array attachments{color, ambient};
    frame_outputs outputs{layout, std::span{attachments}.first(attenuates ? 2U : 1U), true};
    auto& target = outputs.colors.front();
    target.blend = true;
    target.source_color = target.source_alpha = gfx::blend_factor::source_alpha;
    target.destination_color = target.destination_alpha =
        run.blend == KHAOZ_RENDER_DECAL_ADDITIVE ? gfx::blend_factor::one : gfx::blend_factor::inverse_source_alpha;
    if (attenuates) {
        // Ambient occlusion subtracts what is left of the indirect light, so the blob dims it and keeps its coverage.
        auto& diffuse = outputs.colors[1];
        diffuse.blend = true;
        diffuse.source_color = diffuse.source_alpha = gfx::blend_factor::zero;
        diffuse.destination_color = gfx::blend_factor::inverse_source_alpha;
        diffuse.destination_alpha = gfx::blend_factor::one;
    }
    gfx::pipeline_desc desc{.streams = decal_stream, .attributes = decal_attributes, .depth_clip = false};
    outputs.apply(desc);
    // The quad sits on the far plane, so greater and equal split geometry and background without an overlap.
    desc.depth = gfx::depth_attachment{.format = layout.describe(depth).format,
                                       .test = true,
                                       .comparison = run.background ? gfx::compare::equal : gfx::compare::greater};
    return context.pipeline({decal_program, attenuates ? std::string_view{"ambient-blob"} : std::string_view{}}, desc,
                            set_zero);
}

gfx::framebuffer_handle decal_framebuffer(pass_context& context, bool attenuates) {
    auto& targets = context.targets;
    const auto lit = targets.attachment(color);
    if (attenuates)
        return targets.framebuffer(std::array{lit, ambient_diffuse_texture(context)}, targets.attachment(depth));
    return targets.framebuffer(std::array{lit}, targets.attachment(depth));
}

} // namespace

pass_access ground_decal_upload::access(const pass_context& context) const {
    return {.active = context.frame.images.decals.instance_count() != 0};
}

void ground_decal_upload::ensure_layout(gfx::device gpu) {
    if (layout_.borrow().id() == 0)
        layout_ = gpu.create_layout(decal_layout);
}

void ground_decal_upload::reserve_ambient_blobs(pass_context& context) {
    constexpr decal_run blobs{KHAOZ_RENDER_DECAL_ALPHA, false, 0, 0};
    ensure_layout(context.renderer.gpu);
    static_cast<void>(decal_pipeline(context, blobs, layout(), true));
    static_cast<void>(decal_framebuffer(context, true));
}

void ground_decal_upload::prepare(pass_context& context) {
    const auto gpu = context.renderer.gpu;
    ensure_layout(gpu);
    frame_.ensure(gpu);
    const auto count = context.frame.images.decals.instance_count();
    const auto capacity = live_ ? live_->capacity : 0U;
    if (count <= capacity)
        return;
    p1_vertex_buffer grown{.stride = sizeof(decal_instance), .minimum = 8, .capacity = capacity};
    grown.ensure(gpu, count);
    pending_ = std::make_unique<p1_vertex_buffer>(std::move(grown));
}

void ground_decal_upload::record(pass_context& context) {
    const auto& decals = context.frame.images.decals;
    upload(context.commands, frame_.buffer(), decals.frame);
    uint32_t offset = 0;
    for (const auto& batch : decals.batches) {
        if (batch.instances.empty())
            continue;
        const auto rows = std::as_bytes(std::span{batch.instances});
        context.commands.update_buffer(instances(), offset, rows);
        offset += static_cast<uint32_t>(rows.size());
    }
}

void ground_decal_upload::publish() noexcept {
    if (pending_)
        live_ = std::move(pending_);
}

void ground_decal_upload::abandon() noexcept {
    layout_.abandon();
    frame_.abandon();
    if (live_)
        live_->storage.abandon();
    if (pending_)
        pending_->storage.abandon();
}

gfx::resource_binding ground_decal_upload::frame() const noexcept {
    return {frame_.buffer().id(), 0, sizeof(decal_frame_uniform)};
}

pass_access ground_decal_pass::access(const pass_context& context) const {
    const auto& images = context.frame.images;
    const std::span targets = context.targets.layout().key().output.samples > 1 ? ms_decal_targets : decal_targets;
    const auto count = images.environment.has_atmosphere ? 5U : 4U;
    if (attenuates_ambient(context, stage_))
        return {.reads = std::span{ambient_blob_reads}.first(count),
                .writes = ambient_blob_writes,
                .active = !images.decals.batch(stage_).instances.empty()};
    const auto used = targets.first(count);
    return {.reads = stage_ == decal_stage::blob_shadows ? used.subspan(1) : used,
            .writes = targets.subspan(1, 1),
            .active = !images.decals.batch(stage_).instances.empty()};
}

void ground_decal_pass::prepare(pass_context& context) {
    auto& targets = context.targets;
    const auto layout = uploads_.layout();
    const bool attenuates = attenuates_ambient(context, stage_);
    pipelines_ = {};
    for (const auto& run : context.frame.images.decals.batch(stage_).runs) {
        auto& pipeline = pipelines_.at(pipeline_slot(run));
        if (pipeline == nullptr)
            pipeline = &decal_pipeline(context, run, layout, attenuates);
    }
    framebuffer_ = decal_framebuffer(context, attenuates);
    const auto atmosphere = context.renderer.rigid.atmosphere();
    set_ = targets.resource_set(decal_program, layout,
                                std::array{binding{targets.texture(depth_color).id()},
                                           binding{context.renderer.rigid.point_sampler().id()}, uploads_.frame(),
                                           binding{targets.texture(normal).id()},
                                           binding{atmosphere.uniform.id(), 0, sizeof(atmosphere_uniform)},
                                           binding{atmosphere.sky_view.id()}, binding{atmosphere.sampler.id()}});
}

void ground_decal_pass::record(pass_context& context) {
    const auto& commands = context.commands;
    const auto& decals = context.frame.images.decals;
    const bool ground = stage_ == decal_stage::ground_decals;
    const auto slot = ground ? decal_frame_slot_bytes : 0U;
    const auto first = ground ? static_cast<uint32_t>(decals.batch(decal_stage::blob_shadows).instances.size()) : 0U;
    commands.set_framebuffer(framebuffer_);
    commands.set_vertex_buffer(0, uploads_.instances());
    for (const auto& run : decals.batch(stage_).runs) {
        pipelines_.at(pipeline_slot(run))->bind(commands, std::array{gfx::graphics_set_binding{0, set_, slot}});
        commands.draw(6, run.count, 0, first + run.start);
        ++context.result.recorded_draw_count;
        ++context.result.scene_draw_count;
    }
    ++context.result.recorded_pass_count;
}

} // namespace khaoz::render
