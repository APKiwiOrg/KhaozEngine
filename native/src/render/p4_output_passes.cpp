#include "p4_output_passes.hpp"
#include "p1_recording_passes.hpp"
#include "renderer_state.hpp"
#include "temporal_resolve_passes.hpp"

namespace khaoz::render {
namespace {

using enum frame_target;

constexpr std::array color_read{ms_scene_color};
constexpr std::array depth_normal_read{ms_scene_depth_color, ms_scene_normal};
constexpr std::array color_write{recording_target{color}};
constexpr std::array depth_normal_write{recording_target{depth_color}, recording_target{normal}};
constexpr std::array ping_a_access{recording_target{ping_a}};
constexpr std::array ping_b_access{recording_target{ping_b}};
constexpr std::array history_access{resolved_history};
constexpr std::array display_a_access{display_ping_a};
constexpr std::array display_b_access{display_ping_b};

} // namespace

pass_access p4_scene_resolve::access(const pass_context& context) const {
    const bool multisampled = context.targets.layout().key().output.samples > 1;
    if (stage_ == scene_resolve_stage::color)
        return {color_read, color_write, multisampled};
    if (stage_ == scene_resolve_stage::blob_depth)
        return {.reads = std::span{depth_normal_read}.first<1>(),
                .writes = std::span{depth_normal_write}.first<1>(),
                .active =
                    multisampled && !context.frame.images.decals.batch(decal_stage::blob_shadows).instances.empty()};
    return {depth_normal_read, depth_normal_write, multisampled};
}

void p4_scene_resolve::record(record_context& context) {
    const auto resolve = [&](frame_target kind, gfx::resolve_source_store store = gfx::resolve_source_store::discard) {
        context.commands.resolve_texture(context.targets.attachment(kind), context.targets.texture(kind), store);
    };
    if (stage_ == scene_resolve_stage::color) {
        resolve(color);
    } else if (stage_ == scene_resolve_stage::blob_depth) {
        resolve(depth_color, gfx::resolve_source_store::preserve);
    } else {
        resolve(depth_color);
        resolve(normal);
    }
    ++context.result.recorded_pass_count;
}

frame_target final_post_source(const prepared_frame& frame) noexcept { return frame.images.filters.route.source(); }

std::span<const recording_target> post_source_access(const prepared_frame& frame) noexcept {
    const auto source = final_post_source(frame);
    const bool resolved = frame.temporal.resolve();
    if (source == ping_a)
        return resolved ? display_a_access : ping_a_access;
    if (source == ping_b)
        return resolved ? display_b_access : ping_b_access;
    return resolved ? history_access : color_write;
}

pass_access p4_downsample::access(const pass_context& context) const {
    const auto targets = post_source_access(context.frame);
    const auto levels = context.targets.layout().describe_resolved(final_post_source(context.frame)).mip_levels;
    return {targets, targets, levels > 1 && !context.frame.temporal.resolve()};
}

void p4_downsample::record(record_context& context) {
    context.commands.generate_mipmaps(context.targets.texture(final_post_source(context.frame)));
    ++context.result.recorded_pass_count;
}

pass_access motion_vectors_view::access(const pass_context& context) const {
    static constexpr std::array reads{recording_target{frame_target::motion}};
    static constexpr std::array writes{recording_target{frame_target::host}};
    return {reads, writes, context.frame.temporal.primary.diagnostics.debug_mode == KHAOZ_RENDER_DEBUG_MOTION_VECTORS};
}

void motion_vectors_view::prepare(pass_context& context) {
    pipeline_ = &context.pipeline({"post.motionVectorsView", {}}, post_pipeline(context.host_outputs));
    const auto source = context.targets.texture(frame_target::motion);
    const auto sampler = context.renderer.rigid.point_sampler();
    set_ = context.targets.resource_set(
        "post.motionVectorsView", pipeline_->layout(0),
        std::array{gfx::resource_binding{source.id()}, gfx::resource_binding{sampler.id()}});
}

void motion_vectors_view::record(record_context& context) {
    context.commands.set_framebuffer(context.host_target);
    fullscreen(context.commands, *pipeline_, set_);
    ++context.result.recorded_pass_count;
    ++context.result.recorded_draw_count;
}

} // namespace khaoz::render
