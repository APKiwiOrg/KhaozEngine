#include "p4_post_chain.hpp"

#include "gfx/error.hpp"
#include "p4_screen_effects.hpp"
#include "renderer_state.hpp"

#include <new>

namespace khaoz::render {
namespace {

using enum frame_target;
using binding = gfx::resource_binding;

constexpr std::string_view bloom_a = "post.bloom.a";
constexpr std::string_view bloom_b = "post.bloom.b";
constexpr std::string_view grade_set = "post.tonemap.grade";
constexpr std::array scene_input{recording_target{color}};
constexpr std::array edge_inputs{recording_target{color}, recording_target{normal}, recording_target{depth_color}};
constexpr std::array distortion_inputs{recording_target{color}, recording_target{distortion_field},
                                       recording_target{normal}, recording_target{depth_color}};
constexpr std::array ping_outputs{recording_target{ping_a}, recording_target{ping_b}};

} // namespace

void post_uniform_upload::prepare(pass_context& context) {
    const auto gpu = context.renderer.gpu;
    for (const auto& hop : context.frame.images.filters.route.hops()) {
        switch (hop.filter) {
        case post_filter::distortion:
            apply.ensure(gpu);
            break;
        case post_filter::bloom:
            bright.ensure(gpu);
            horizontal.ensure(gpu);
            vertical.ensure(gpu);
            composite.ensure(gpu);
            break;
        case post_filter::tone:
            tone.ensure(gpu);
            break;
        case post_filter::palette:
            palette.ensure(gpu);
            break;
        case post_filter::edge:
            edge.ensure(gpu);
            break;
        case post_filter::fxaa:
            fxaa.ensure(gpu);
            break;
        case post_filter::sharpen:
            sharpen.ensure(gpu);
            break;
        }
    }
}

void post_uniform_upload::record(pass_context& context) {
    const auto& images = context.frame.images;
    for (const auto& hop : images.filters.route.hops()) {
        switch (hop.filter) {
        case post_filter::distortion:
            upload(context.commands, apply.buffer(), images.distortion.apply);
            break;
        case post_filter::bloom:
            upload(context.commands, bright.buffer(), images.filters.bloom.bright);
            upload(context.commands, horizontal.buffer(), images.filters.bloom.horizontal);
            upload(context.commands, vertical.buffer(), images.filters.bloom.vertical);
            upload(context.commands, composite.buffer(), images.filters.bloom.composite);
            break;
        case post_filter::tone: {
            auto data = images.tone;
            data[3] = context.grade_applied ? context.frame.post.grade_strength : 0.0F;
            upload(context.commands, tone.buffer(), data);
            break;
        }
        case post_filter::palette:
            upload(context.commands, palette.buffer(), images.filters.palette);
            break;
        case post_filter::edge:
            upload(context.commands, edge.buffer(), images.edge);
            break;
        case post_filter::fxaa:
            upload(context.commands, fxaa.buffer(), images.filters.fxaa);
            break;
        case post_filter::sharpen:
            upload(context.commands, sharpen.buffer(), images.filters.sharpen);
            break;
        }
    }
}

void post_uniform_upload::abandon() noexcept {
    apply.abandon();
    tone.abandon();
    edge.abandon();
    palette.abandon();
    fxaa.abandon();
    sharpen.abandon();
    bright.abandon();
    horizontal.abandon();
    vertical.abandon();
    composite.abandon();
}

pass_access p4_post_chain::access(const pass_context& context) const {
    const auto hops = context.frame.images.filters.route.hops();
    if (hops.empty())
        return {};
    const bool outline = (context.frame.post.flags & KHAOZ_RENDER_POST_OUTLINE) != 0;
    auto inputs = outline ? std::span<const recording_target>{edge_inputs} : scene_input;
    if (hops.front().filter == post_filter::distortion)
        inputs = std::span{distortion_inputs}.first(outline ? 4 : 2);
    return {inputs, std::span{ping_outputs}.first(hops.size() == 1 ? 1 : 2)};
}

void p4_post_chain::prepare(pass_context& context) {
    draw_count_ = 0;
    const auto flags = context.frame.post.flags;
    if ((flags & KHAOZ_RENDER_POST_BLOOM) == 0) {
        context.targets.release_pass_texture(bloom_a);
        context.targets.release_pass_texture(bloom_b);
    }
    if (!context.frame.images.has_tone)
        context.targets.release_resource_sets(grade_set);
    for (const auto& hop : context.frame.images.filters.route.hops())
        prepare_hop(context, hop);
}

void p4_post_chain::prepare_hop(pass_context& context, const post_hop& hop) {
    auto& targets = context.targets;
    const auto input = binding{targets.texture(hop.source).id()};
    const auto output = targets.attachment(hop.destination);
    const auto linear = binding{context.renderer.rigid.linear_sampler().id()};
    const auto point = binding{context.renderer.rigid.point_sampler().id()};
    switch (hop.filter) {
    case post_filter::distortion:
        add_draw(context, {"post.distortionApply", {}}, "post.distortionApply", output,
                 std::array{input, binding{targets.texture(distortion_field).id()}, linear, uniforms_.apply.binding()});
        break;
    case post_filter::bloom:
        prepare_bloom(context, hop);
        break;
    case post_filter::tone:
        prepare_tone(context, output, {input, linear, uniforms_.tone.binding()});
        break;
    case post_filter::palette:
        add_draw(context, {"post.palette", {}}, "post.palette", output,
                 std::array{input, point, uniforms_.palette.binding()});
        break;
    case post_filter::edge:
        add_draw(context, {"post.edge", {}}, "post.edge", output,
                 std::array{input, binding{targets.texture(normal).id()}, binding{targets.texture(depth_color).id()},
                            point, uniforms_.edge.binding()});
        break;
    case post_filter::fxaa:
        add_draw(context, {"post.fxaa", {}}, "post.fxaa", output, std::array{input, linear, uniforms_.fxaa.binding()});
        break;
    case post_filter::sharpen:
        if (point_clamp_.borrow().id() == 0)
            point_clamp_ = context.renderer.gpu.create_sampler({});
        add_draw(context, {"temporal.sharpen", {}}, "temporal.sharpen", output,
                 std::array{input, binding{point_clamp_.borrow().id()}, uniforms_.sharpen.binding()});
        break;
    }
}

void p4_post_chain::prepare_tone(pass_context& context, gfx::texture_handle output,
                                 const std::array<binding, 3>& bindings) {
    auto& targets = context.targets;
    const auto target = targets.framebuffer(std::array{output});
    auto& grade = context.grade;
    const auto atlas = context.renderer.assets.grade_atlas(grade.look_key);
    if (atlas.id() != 0 && !grade.failure) {
        try {
            const auto prepared = prepare_draw(context, {"post.tonemap", "grade"}, grade_set, target,
                                               std::array{bindings[0], bindings[1], bindings[2], binding{atlas.id()}});
            draws_.at(draw_count_++) = prepared;
            context.grade_applied = true;
            return;
        } catch (const frame_program_failure& error) {
            const auto gpu_reason = error.refusal.gpu_refusal.reason;
            if (gpu_reason == KHAOZ_GPU_REASON_DEVICE_LOST)
                throw;
            grade.failure.emplace(error.status, error.refusal.render.reason, gpu_reason);
        } catch (const gfx::error& error) {
            if (error.refusal.reason == KHAOZ_GPU_REASON_DEVICE_LOST)
                throw;
            grade.failure.emplace(error.status, static_cast<uint32_t>(KHAOZ_ASSETS_REASON_GPU_FAILURE),
                                  error.refusal.reason);
        } catch (const std::bad_alloc&) {
            grade.failure.emplace(KHAOZ_ERROR_OUT_OF_MEMORY, static_cast<uint32_t>(KHAOZ_ASSETS_REASON_HOST_ALLOCATION),
                                  0u);
        }
    }

    targets.release_resource_sets(grade_set);
    context.diagnostics.grade_failure = grade.failure;
    draws_.at(draw_count_++) = prepare_draw(context, {"post.tonemap", {}}, "post.tonemap", target, bindings);
}

void p4_post_chain::prepare_bloom(pass_context& context, const post_hop& hop) {
    using enum gfx::texture_usage;
    auto& targets = context.targets;
    const auto& key = targets.layout().key();
    const gfx::texture_desc half{bloom_extent(key.width), bloom_extent(key.height), key.output.color,
                                 render_target | sampled};
    const auto a = targets.pass_texture(bloom_a, half);
    const auto b = targets.pass_texture(bloom_b, half);
    const auto input = binding{targets.texture(hop.source).id()};
    const auto linear = binding{context.renderer.rigid.linear_sampler().id()};
    add_draw(context, {"post.bloomBright", {}}, "post.bloomBright", a,
             std::array{input, linear, uniforms_.bright.binding()});
    add_draw(context, {"post.bloomBlur", {}}, "post.bloomBlur.horizontal", b,
             std::array{binding{a.id()}, linear, uniforms_.horizontal.binding()});
    add_draw(context, {"post.bloomBlur", {}}, "post.bloomBlur.vertical", a,
             std::array{binding{b.id()}, linear, uniforms_.vertical.binding()});
    add_draw(context, {"post.bloomComposite", {}}, "post.bloomComposite", targets.attachment(hop.destination),
             std::array{input, binding{a.id()}, linear, uniforms_.composite.binding()});
}

void p4_post_chain::add_draw(pass_context& context, frame_pipeline_request program, std::string_view set_name,
                             gfx::texture_handle output, std::span<const gfx::resource_binding> bindings) {
    const auto target = context.targets.framebuffer(std::array{output});
    draws_.at(draw_count_++) = prepare_draw(context, program, set_name, target, bindings);
}

p4_post_chain::draw p4_post_chain::prepare_draw(pass_context& context, frame_pipeline_request program,
                                                std::string_view set_name, gfx::framebuffer_handle target,
                                                std::span<const gfx::resource_binding> bindings) {
    auto& targets = context.targets;
    const frame_outputs outputs{targets.layout(), std::array{ping_a}, false};
    const auto& pipeline = context.pipeline(program, post_pipeline(outputs));
    return {&pipeline, target, targets.resource_set(set_name, pipeline.layout(0), bindings)};
}

void p4_post_chain::record(pass_context& context) {
    for (const auto& item : std::span{draws_}.first(draw_count_)) {
        context.commands.set_framebuffer(item.target);
        fullscreen(context.commands, *item.pipeline, item.set);
    }
    context.result.recorded_pass_count += static_cast<uint32_t>(draw_count_);
    context.result.recorded_draw_count += static_cast<uint32_t>(draw_count_);
}

} // namespace khaoz::render
