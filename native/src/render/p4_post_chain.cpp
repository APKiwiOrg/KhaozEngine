#include "p4_post_chain.hpp"

#include "gfx/error.hpp"
#include "p4_screen_effects.hpp"
#include "renderer_state.hpp"
#include "temporal_resolve_passes.hpp"

#include <new>

namespace khaoz::render {
namespace {

using enum frame_target;
using binding = gfx::resource_binding;

constexpr std::string_view bloom_a = "post.bloom.a";
constexpr std::string_view bloom_b = "post.bloom.b";
constexpr std::string_view distortion_set = "post.distortionApply";
constexpr std::string_view grade_set = "post.tonemap.grade";
constexpr std::array scene_input{recording_target{color}};
constexpr std::array edge_inputs{recording_target{color}, recording_target{normal}, recording_target{depth_color}};
constexpr std::array distortion_inputs{recording_target{color}, recording_target{distortion_field},
                                       recording_target{normal}, recording_target{depth_color}};
constexpr std::array ping_outputs{recording_target{ping_a}, recording_target{ping_b}};
constexpr std::array resolved_inputs{resolved_history, recording_target{distortion_field}};
constexpr std::array display_outputs{display_ping_a, display_ping_b};

} // namespace

void post_uniform_upload::prepare(pass_context& context) {
    const auto gpu = context.renderer.gpu;
    if (context.frame.images.filters.route.outlines_before_resolve())
        edge.ensure(gpu);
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

void post_uniform_upload::record(record_context& context) {
    const auto& images = context.frame.images;
    if (images.filters.route.outlines_before_resolve())
        upload(context.commands, edge.buffer(), images.edge);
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
    const auto written = hops.size() == 1 ? 1U : 2U;
    const bool distorts = hops.front().filter == post_filter::distortion;
    if (context.frame.temporal.resolve())
        return {std::span{resolved_inputs}.first(distorts ? 2 : 1), std::span{display_outputs}.first(written)};
    const bool outline = (context.frame.post.flags & KHAOZ_RENDER_POST_OUTLINE) != 0;
    auto inputs = outline ? std::span<const recording_target>{edge_inputs} : scene_input;
    if (distorts)
        inputs = std::span{distortion_inputs}.first(outline ? 4 : 2);
    return {inputs, std::span{ping_outputs}.first(written)};
}

void p4_post_chain::prepare(pass_context& context) {
    draw_count_ = 0;
    const auto& frame = context.frame;
    post_chain_targets chain{context};
    const auto release_bloom = [](pass_resources& resources) {
        resources.release_image(bloom_a);
        resources.release_image(bloom_b);
    };
    if ((frame.post.flags & KHAOZ_RENDER_POST_BLOOM) == 0)
        release_bloom(chain.resources());
    if (frame.temporal.resolve() && frame.temporal_resolve.internal_bloom == 0)
        release_bloom(context.targets.passes());
    if (!frame.images.filters.route.runs(post_filter::distortion))
        chain.resources().release_sets(distortion_set);
    if (!frame.images.has_tone)
        chain.resources().release_sets(grade_set);
    for (const auto& hop : frame.images.filters.route.hops())
        prepare_hop(context, chain, hop);
}

void p4_post_chain::prepare_hop(pass_context& context, post_chain_targets& chain, const post_hop& hop) {
    const auto& targets = context.targets;
    const auto input = binding{chain.texture(hop.source).id()};
    const auto output = chain.texture(hop.destination);
    const auto linear = binding{context.renderer.rigid.linear_sampler().id()};
    const auto point = binding{context.renderer.rigid.point_sampler().id()};
    switch (hop.filter) {
    case post_filter::distortion: {
        const auto field = targets.texture(distortion_field).id();
        // The other history slot still binds the field that a quality change replaced.
        chain.resources().release_sets_without(distortion_set, field);
        add_draw(context, chain, {distortion_set, {}}, distortion_set, output,
                 std::array{input, binding{field}, linear, uniforms_.apply.binding()});
        break;
    }
    case post_filter::bloom:
        prepare_bloom(context, chain, hop);
        break;
    case post_filter::tone:
        prepare_tone(context, chain, output, {input, linear, uniforms_.tone.binding()});
        break;
    case post_filter::palette:
        add_draw(context, chain, {"post.palette", {}}, "post.palette", output,
                 std::array{input, point, uniforms_.palette.binding()});
        break;
    case post_filter::edge:
        add_draw(context, chain, {"post.edge", {}}, "post.edge", output,
                 std::array{input, binding{targets.texture(normal).id()}, binding{targets.texture(depth_color).id()},
                            point, uniforms_.edge.binding()});
        break;
    case post_filter::fxaa:
        add_draw(context, chain, {"post.fxaa", {}}, "post.fxaa", output,
                 std::array{input, linear, uniforms_.fxaa.binding()});
        break;
    case post_filter::sharpen:
        if (point_clamp_.borrow().id() == 0)
            point_clamp_ = context.renderer.gpu.create_sampler({});
        add_draw(context, chain, {"temporal.sharpen", {}}, "temporal.sharpen", output,
                 std::array{input, binding{point_clamp_.borrow().id()}, uniforms_.sharpen.binding()});
        break;
    }
}

void p4_post_chain::prepare_tone(pass_context& context, post_chain_targets& chain, gfx::texture_handle output,
                                 const std::array<binding, 3>& bindings) {
    const auto target = chain.resources().framebuffer(std::array{output});
    auto& grade = context.grade;
    const auto atlas = context.renderer.assets.grade_atlas(grade.look_key);
    if (atlas.id() != 0 && !grade.failure) {
        try {
            const auto prepared = prepare_draw(context, chain, {"post.tonemap", "grade"}, grade_set, target,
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

    chain.resources().release_sets(grade_set);
    context.diagnostics.grade_failure = grade.failure;
    draws_.at(draw_count_++) = prepare_draw(context, chain, {"post.tonemap", {}}, "post.tonemap", target, bindings);
}

void p4_post_chain::prepare_bloom(pass_context& context, post_chain_targets& chain, const post_hop& hop) {
    const auto half = chain.describe(bloom_extent(chain.width()), bloom_extent(chain.height()));
    const auto a = chain.resources().ensure_image(bloom_a, half);
    const auto b = chain.resources().ensure_image(bloom_b, half);
    const auto input = binding{chain.texture(hop.source).id()};
    const auto linear = binding{context.renderer.rigid.linear_sampler().id()};
    add_draw(context, chain, {"post.bloomBright", {}}, "post.bloomBright", a,
             std::array{input, linear, uniforms_.bright.binding()});
    add_draw(context, chain, {"post.bloomBlur", {}}, "post.bloomBlur.horizontal", b,
             std::array{binding{a.id()}, linear, uniforms_.horizontal.binding()});
    add_draw(context, chain, {"post.bloomBlur", {}}, "post.bloomBlur.vertical", a,
             std::array{binding{b.id()}, linear, uniforms_.vertical.binding()});
    add_draw(context, chain, {"post.bloomComposite", {}}, "post.bloomComposite", chain.texture(hop.destination),
             std::array{input, binding{a.id()}, linear, uniforms_.composite.binding()});
}

void p4_post_chain::add_draw(pass_context& context, post_chain_targets& chain, frame_pipeline_request program,
                             std::string_view set_name, gfx::texture_handle output,
                             std::span<const gfx::resource_binding> bindings) {
    const auto target = chain.resources().framebuffer(std::array{output});
    draws_.at(draw_count_++) = prepare_draw(context, chain, program, set_name, target, bindings);
}

p4_post_chain::draw p4_post_chain::prepare_draw(pass_context& context, post_chain_targets& chain,
                                                frame_pipeline_request program, std::string_view set_name,
                                                gfx::framebuffer_handle target,
                                                std::span<const gfx::resource_binding> bindings) {
    const frame_outputs outputs{context.targets.layout(), std::array{ping_a}, false};
    const auto& pipeline = context.pipeline(program, post_pipeline(outputs));
    return {&pipeline, target,
            chain.resources().resource_set(set_name, pipeline.layout(0), bindings, chain.source_slot())};
}

void p4_post_chain::record(record_context& context) {
    for (const auto& item : std::span{draws_}.first(draw_count_)) {
        context.commands.set_framebuffer(item.target);
        fullscreen(context.commands, *item.pipeline, item.set);
    }
    context.result.recorded_pass_count += static_cast<uint32_t>(draw_count_);
    context.result.recorded_draw_count += static_cast<uint32_t>(draw_count_);
}

} // namespace khaoz::render
