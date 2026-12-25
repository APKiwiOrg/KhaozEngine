#include "p1_recording_passes.hpp"

#include "ambient_occlusion_pass.hpp"
#include "directional_shadow_pass.hpp"
#include "p4_environment_passes.hpp"
#include "p4_output_passes.hpp"
#include "point_shadow_pass.hpp"
#include "renderer_state.hpp"

#include <algorithm>
#include <stdexcept>
#include <utility>

namespace khaoz::render {
namespace {

using enum frame_target;
using enum gfx::vertex_format;

// The optional diffuse leads and the motion pair trails, so every single-sample output set is one span.
constexpr std::array rigid_writes{ambient_diffuse_target,          recording_target{color}, recording_target{normal},
                                  recording_target{depth_color},   recording_target{depth}, recording_target{motion},
                                  recording_target{lit_visibility}};
constexpr std::array ms_rigid_writes{ms_scene_color, ms_scene_normal, ms_scene_depth_color, recording_target{depth}};
constexpr std::array starfield_reads{recording_target{color}, recording_target{depth}};
constexpr std::array starfield_writes{recording_target{color}};
constexpr std::array ms_starfield_reads{ms_scene_color, recording_target{depth}};
constexpr std::array ms_starfield_writes{ms_scene_color};
constexpr std::array scene_color{color};
constexpr std::array rigid_streams{gfx::vertex_stream{64}, gfx::vertex_stream{128, 1}};
constexpr std::array<gfx::vertex_attribute, 15> rigid_attributes{{
    {0, 0, float3},
    {0, 12, float3},
    {0, 24, float4},
    {0, 40, float2},
    {0, 48, float4},
    {1, 0, float4},
    {1, 16, float4},
    {1, 32, float4},
    {1, 48, float4},
    {1, 64, float4},
    {1, 80, float4},
    {1, 96, float4},
    {1, 112, float1},
    {1, 116, float2},
    {1, 124, float1},
}};

gfx::color clear_value(frame_target target, const khaoz_render_post_settings& post) noexcept {
    switch (target) {
    case motion:
        return {65504.0F, 65504.0F, 0.0F, 0.0F};
    case lit_visibility:
        return {1.0F, 1.0F, 1.0F, 1.0F};
    case ambient:
        return {};
    default:
        return {post.clear_color[0], post.clear_color[1], post.clear_color[2], 0.0F};
    }
}

} // namespace

void enable_depth(gfx::pipeline_desc& pipeline, gfx::compare comparison, bool write) {
    if (!pipeline.depth)
        throw std::invalid_argument("A depth-tested frame pipeline needs a depth attachment");
    pipeline.depth->test = true;
    pipeline.depth->write = write;
    pipeline.depth->comparison = comparison;
}

void p1_vertex_buffer::ensure(gfx::device gpu, uint32_t count) {
    if (count <= capacity)
        return;
    const uint32_t limit = UINT32_MAX / stride;
    if (count > limit)
        throw std::length_error("The vertex data exceeds the GPU buffer size limit");
    const auto grown = static_cast<uint32_t>(std::min(uint64_t{capacity} * 2, uint64_t{limit}));
    const auto next = std::max({count, minimum, grown});
    storage = gpu.create_buffer(next * stride, gfx::buffer_usage::vertex);
    capacity = next;
}

void p1_frame_upload::prepare(pass_context& context) {
    const auto gpu = context.renderer.gpu;
    blit.ensure(gpu);
    const auto& images = context.frame.images;
    instances.ensure(gpu, static_cast<uint32_t>(images.rigid.images.size()));
    if (!images.has_motion) {
        replace_ = live_ != nullptr;
        return;
    }
    const auto slots = static_cast<uint32_t>(context.motion->slots.size());
    const auto count = static_cast<uint32_t>(context.motion->transforms.size());
    if (live_ && slots <= live_->slots.capacity && count <= live_->capacity)
        return;
    const auto old_slots = live_ ? live_->slots.capacity : 0U;
    const auto old_count = live_ ? live_->capacity : 0U;
    const auto grow = [](uint32_t old, uint32_t needed) { return needed <= old ? old : std::max(needed, old * 2U); };
    pending_ = std::make_unique<motion_buffers>();
    pending_->frame.ensure(gpu);
    pending_->slots.ensure(gpu, grow(old_slots, slots));
    pending_->capacity = std::max(64U, grow(old_count, count));
    pending_->transforms = gpu.create_buffer(pending_->capacity * 64U, gfx::buffer_usage::structured_read);
    if (live_)
        context.targets.passes().release_sets_naming(
            std::array{live_->frame.buffer().id(), live_->transforms.borrow().id()});
    replace_ = true;
}

void p1_frame_upload::record(pass_context& context) {
    const auto& images = context.frame.images;
    upload(context.commands, blit.buffer(), images.final);
    if (!images.rigid.images.empty())
        upload(context.commands, instances.storage.borrow(), images.rigid.images);
    if (images.has_motion) {
        const auto& buffers = *motion();
        upload(context.commands, buffers.frame.buffer(), context.motion->frame);
        if (!context.motion->slots.empty())
            upload(context.commands, buffers.slots.storage.borrow(), context.motion->slots);
        if (!context.motion->transforms.empty())
            upload(context.commands, buffers.transforms.borrow(), context.motion->transforms);
    }
}

void p1_frame_upload::publish() noexcept {
    if (replace_)
        live_ = std::move(pending_);
    replace_ = false;
}

void p1_frame_upload::discard() noexcept {
    pending_.reset();
    replace_ = false;
}

void motion_buffers::abandon() noexcept {
    frame.abandon();
    slots.storage.abandon();
    transforms.abandon();
}

void p1_frame_upload::abandon() noexcept {
    blit.abandon();
    instances.storage.abandon();
    if (live_)
        live_->abandon();
    if (pending_)
        pending_->abandon();
}

std::span<const recording_target> opaque_attachments(const pass_context& context) {
    const auto& output = context.targets.layout().key().output;
    if (output.samples > 1)
        return ms_rigid_writes;
    const auto motion_count = output.motion ? 1U + static_cast<uint32_t>(output.lit_visibility) : 0U;
    const auto skipped = context.frame.images.ambient_occlusion.requested ? 0U : 1U;
    return std::span{rigid_writes}.first(5U + motion_count).subspan(skipped);
}

pass_access p1_opaque::access(const pass_context& context) const {
    const auto writes = opaque_attachments(context);
    const bool directional = shadows_ != nullptr && has_directional_shadow(context.frame.shadow);
    const bool point = !context.frame.images.point_lights.records.empty();
    static constexpr std::array combined_shadows{directional_shadow_target.front(), point_shadow_target.front()};
    if (context.frame.images.environment.has_atmosphere) {
        static constexpr std::array all{combined_shadows[0], combined_shadows[1], atmosphere_sky_view_target[0]};
        static constexpr std::array directional_fog{all[0], all[2]};
        if (directional && point)
            return {.reads = all, .writes = writes};
        if (directional)
            return {.reads = directional_fog, .writes = writes};
        if (point)
            return {.reads = std::span{all}.last<2>(), .writes = writes};
        return {.reads = atmosphere_sky_view_target, .writes = writes};
    }
    if (directional && point)
        return {.reads = combined_shadows, .writes = writes};
    if (directional)
        return {.reads = directional_shadow_target, .writes = writes};
    if (point)
        return {.reads = point_shadow_target, .writes = writes};
    return {.writes = writes};
}

gfx::framebuffer_handle opaque_framebuffer(pass_context& context) {
    const auto layout = opaque_layout(context);
    std::array<gfx::texture_handle, frame_target_layout::max_color_count> colors{};
    std::ranges::transform(layout.opaque_colors(), colors.begin(), [&](auto kind) {
        return kind == ambient ? ambient_diffuse_texture(context) : context.targets.attachment(kind);
    });
    return context.targets.framebuffer(std::span{colors}.first(layout.opaque_colors().size()),
                                       context.targets.attachment(depth));
}

const frame_pipeline& rigid_pipeline(pass_context& context, std::string_view program, const motion_input& motion) {
    const auto layout = opaque_layout(context);
    const frame_outputs outputs{layout, layout.opaque_colors(), true};
    const auto& output = layout.key().output;
    std::array<gfx::vertex_stream, rigid_streams.size() + 1> streams{};
    std::ranges::copy(rigid_streams, streams.begin());
    streams.back() = motion.stream;
    std::array<gfx::vertex_attribute, rigid_attributes.size() + 1> attributes{};
    std::ranges::copy(rigid_attributes, attributes.begin());
    attributes.back() = {static_cast<uint32_t>(rigid_streams.size()), 0, motion.format};
    const std::size_t unread = output.motion ? 0 : 1;
    gfx::pipeline_desc desc{.streams = std::span{streams}.first(streams.size() - unread),
                            .attributes = std::span{attributes}.first(attributes.size() - unread)};
    outputs.apply(desc);
    enable_depth(desc, gfx::compare::less_equal, true);
    auto& renderer = context.renderer;
    return context.pipeline({program, output.model_variant()}, desc, renderer.rigid.layout(renderer.programs));
}

opaque_target prepare_opaque_target(pass_context& context) {
    const bool motion = context.targets.layout().key().output.motion;
    return {&rigid_pipeline(context, motion ? "model.rigid-motion" : "model.rigid"), opaque_framebuffer(context)};
}

void p1_opaque::prepare(pass_context& context) {
    target_ = prepare_opaque_target(context);
    if (context.targets.layout().key().output.motion) {
        const auto& motion_upload = *buffers_.motion();
        const gfx::resource_binding transforms{motion_upload.transforms.borrow().id(), 0, motion_upload.capacity * 64U};
        motion_set_ = context.targets.resource_set("model.rigid-motion", target_.pipeline->layout(1),
                                                   std::array{motion_upload.frame.binding(), transforms});
    }
}

void p1_opaque::record(pass_context& context) {
    const auto& frame = context.frame;
    const auto& commands = context.commands;
    auto& result = context.result;
    const auto& images = frame.images;
    commands.set_framebuffer(target_.framebuffer);
    const auto layout = opaque_layout(context);
    for (uint32_t attachment = 0; const auto kind : layout.opaque_colors())
        commands.clear_color(attachment++, clear_value(kind, frame.post));
    commands.clear_depth(1.0F);
    const bool directional = shadows_ != nullptr && has_directional_shadow(frame.shadow);
    const auto point_tail = point_shadows_ != nullptr ? point_shadows_->receiver_tail() : std::span<const float>{};
    if (directional || !point_tail.empty()) {
        auto model = images.model;
        if (directional)
            std::ranges::copy(shadows_->receivers(), model.begin() + cascade_receiver_offset);
        std::ranges::copy(point_tail, model.begin() + 252);
        upload(commands, context.renderer.rigid.frame_uniform(), model);
    } else {
        upload(commands, context.renderer.rigid.frame_uniform(), images.model);
    }
    commands.set_pipeline(target_.pipeline->pipeline());
    ++result.recorded_pass_count;
    result.culled_rigid_instance_count = images.rigid.culled_count;
    result.shadow_only_rigid_instance_count = images.rigid.shadow_only_count;
    result.visible_rigid_instance_count =
        frame.results.rigid_instance_count - images.rigid.culled_count - images.rigid.shadow_only_count;
    result.rigid_instance_upload_bytes = static_cast<uint32_t>(images.rigid.images.size() * sizeof(rigid_image));
    const auto counted = result.scene_draw_count;
    draw_rigid(context);
    result.recorded_draw_count += result.scene_draw_count - counted;
}

void p1_opaque::draw_rigid(pass_context& context) const {
    const auto& instances = context.frame.images.rigid;
    const auto& commands = context.commands;
    auto& result = context.result;
    for (const auto& run : instances.runs) {
        if (run.count == 0)
            continue;
        const auto mesh = context.renderer.assets.mesh_for_packet(run.mesh_key);
        if (!mesh)
            continue;
        const auto visible = std::span{instances.main_pass}.subspan(run.start, run.count);
        if (std::ranges::none_of(visible, [](auto bit) { return bit != 0; }))
            continue;
        commands.set_resource_set(0, mesh->material_set);
        commands.set_vertex_buffer(0, mesh->vertices);
        commands.set_vertex_buffer(1, buffers_.instances.storage.borrow());
        if (context.frame.images.has_motion) {
            commands.set_resource_set(1, motion_set_);
            commands.set_vertex_buffer(2, buffers_.motion()->slots.storage.borrow());
        }
        commands.set_index_buffer(mesh->indices, mesh->index_format);
        uint32_t start = 0;
        while (start < run.count) {
            while (start < run.count && visible[start] == 0)
                ++start;
            uint32_t end = start;
            while (end < run.count && visible[end] != 0)
                ++end;
            if (start != end) {
                const auto count = end - start;
                commands.draw_indexed(mesh->index_count, count, 0, 0, run.start + start);
                ++result.scene_draw_count;
                result.drawn_rigid_instance_count += count;
                result.rigid_triangle_count += uint64_t{mesh->index_count / 3U} * count;
            }
            start = end;
        }
    }
}

pass_access p1_starfield::access(const pass_context& context) const {
    const bool active = context.frame.images.has_starfield && draws_background(stage_, context);
    if (context.targets.layout().key().output.samples > 1)
        return {ms_starfield_reads, ms_starfield_writes, active};
    return {starfield_reads, starfield_writes, active};
}

void p1_starfield::prepare(pass_context& context) {
    auto& targets = context.targets;
    const frame_outputs outputs{targets.layout(), scene_color, true};
    auto desc = post_pipeline(outputs);
    enable_depth(desc, gfx::compare::equal, false);
    pipeline_ = &context.pipeline({"sky.starfield", {}}, desc);
    uniform_.ensure(context.renderer.gpu);
    framebuffer_ = targets.framebuffer(std::array{targets.attachment(color)}, targets.attachment(depth));
    // Each stage owns a uniform, so one set name for both would replace the set on every view of a resolving frame.
    const std::string_view set_name =
        stage_ == background_stage::ordinary ? "sky.starfield" : "sky.starfield.before-copy";
    set_ = targets.resource_set(set_name, pipeline_->layout(0), std::array{uniform_.binding()});
}

void p1_starfield::record(pass_context& context) {
    upload(context.commands, uniform_.buffer(), context.frame.images.starfield);
    context.commands.set_framebuffer(framebuffer_);
    fullscreen(context.commands, *pipeline_, set_);
    ++context.result.recorded_pass_count;
    ++context.result.recorded_draw_count;
    ++context.result.scene_draw_count;
}

} // namespace khaoz::render
