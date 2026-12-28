#include "ambient_occlusion_pass.hpp"

#include "foliage_pass.hpp"
#include "ground_decal_pass.hpp"
#include "ground_pass.hpp"
#include "refused_creation.hpp"
#include "renderer_state.hpp"
#include "skinned_geometry_pass.hpp"

#include <array>

namespace khaoz::render {
namespace {

using binding = gfx::resource_binding;
using enum frame_target;

constexpr std::string_view diffuse_image = "ao.diffuse";
constexpr std::string_view occlusion_image = "ao.occlusion";
constexpr std::array ao_reads{ambient_diffuse_target, recording_target{color}, recording_target{normal},
                              recording_target{depth_color}, recording_target{depth}};
constexpr std::array ao_writes{recording_target{occlusion_image}, recording_target{color}};

gfx::pipeline_desc composite_pipeline(frame_outputs& outputs) {
    auto& target = outputs.colors.front();
    target.blend = true;
    target.source_color = target.destination_color = gfx::blend_factor::one;
    target.color_operation = gfx::blend_operation::reverse_subtract;
    target.source_alpha = gfx::blend_factor::zero;
    target.destination_alpha = gfx::blend_factor::one;
    return post_pipeline(outputs);
}

void release(frame_targets& targets) {
    targets.release_pass_texture(diffuse_image);
    targets.release_pass_texture(occlusion_image);
}

} // namespace

frame_target_layout opaque_layout(const pass_context& context) {
    auto key = context.targets.layout().key();
    key.output.ambient = context.frame.images.ambient_occlusion.requested;
    return frame_target_layout{key};
}

gfx::texture_handle ambient_diffuse_texture(pass_context& context) {
    return context.targets.pass_texture(diffuse_image, opaque_layout(context).describe(ambient));
}

std::optional<khaoz_render_ambient_occlusion_failure> ambient_occlusion_pass::reserve(pass_context& context) {
    if (!context.frame.images.ambient_occlusion.requested) {
        release(context.targets);
        return std::nullopt;
    }
    const auto refusal = refused_creation([&] { create(context); });
    if (!refusal)
        return std::nullopt;
    release(context.targets);
    return khaoz_render_ambient_occlusion_failure{refusal->status, refusal->reason, refusal->gpu_reason};
}

void ambient_occlusion_pass::create(pass_context& context) {
    using enum gfx::texture_usage;
    auto& targets = context.targets;
    const auto& key = targets.layout().key();
    const auto diffuse = ambient_diffuse_texture(context);
    const gfx::texture_desc half{(key.width + 1) / 2, (key.height + 1) / 2, gfx::pixel_format::r8_unorm,
                                 sampled | render_target};
    const auto occlusion = targets.pass_texture(occlusion_image, half);
    uniform_.ensure(context.renderer.gpu);

    const std::array horizon_color{gfx::color_attachment{half.format}};
    const auto& horizon = context.pipeline({"ao.horizon", {}}, {.colors = horizon_color, .depth_clip = false});
    frame_outputs lit{targets.layout(), std::array{color}, true};
    const auto& composite = context.pipeline({"ao.composite", {}}, composite_pipeline(lit));
    const std::array inputs{binding{targets.texture(depth_color).id()},
                            binding{targets.texture(normal).id()},
                            binding{diffuse.id()},
                            binding{context.renderer.rigid.point_sampler().id()},
                            uniform_.binding(),
                            binding{occlusion.id()}};
    horizon_ = {&horizon, targets.framebuffer(std::array{occlusion}),
                targets.resource_set("ao.horizon", horizon.layout(0), std::span{inputs}.first<5>())};
    composite_ = {&composite, targets.framebuffer(std::array{targets.attachment(color)}, targets.attachment(depth)),
                  targets.resource_set("ao.composite", composite.layout(0), inputs)};

    // The opaque, ground, foliage, skinned and blob passes meet these again in the caches, so none can refuse a frame
    // that has them.
    static_cast<void>(prepare_opaque_target(context));
    reserve_ground_pipelines(context);
    reserve_foliage_pipelines(context);
    reserve_skinned_pipelines(context);
    decals_.reserve_ambient_blobs(context);
}

pass_access ambient_occlusion_pass::access(const pass_context& context) const {
    return {ao_reads, ao_writes, context.frame.images.ambient_occlusion.draws};
}

void ambient_occlusion_pass::record(record_context& context) {
    upload(context.commands, uniform_.buffer(), context.frame.images.ambient_occlusion.frame);
    for (const auto& draw : {horizon_, composite_}) {
        context.commands.set_framebuffer(draw.framebuffer);
        fullscreen(context.commands, *draw.pipeline, draw.set);
        ++context.result.recorded_pass_count;
        ++context.result.recorded_draw_count;
        ++context.result.scene_draw_count;
    }
}

} // namespace khaoz::render
