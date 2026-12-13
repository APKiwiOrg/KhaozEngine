#include "directional_shadow_pass.hpp"

#include "p1_recording_passes.hpp"
#include "renderer_state.hpp"

#include <algorithm>

namespace khaoz::render {
namespace {

using enum gfx::pixel_format;
using enum gfx::vertex_format;
using enum gfx::texture_usage;
using enum khaoz_render_shadow_pass_flags;

constexpr std::array atlas_colors{gfx::color_attachment{r32_float}};
constexpr gfx::depth_attachment atlas_depth{d32_float_s8_uint, true, true, gfx::compare::less_equal};
constexpr std::array shadow_streams{gfx::vertex_stream{64}, gfx::vertex_stream{128, 1}};
constexpr std::array<gfx::vertex_attribute, 15> shadow_attributes{{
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

bool matrix_changed(const cascade_fits& current, const cascade_fits& previous) {
    if (current.count != previous.count)
        return true;
    return !std::ranges::equal(std::span{current.matrices}.first(current.count),
                               std::span{previous.matrices}.first(previous.count));
}

} // namespace

bool has_directional_shadow(const khaoz_render_shadow_settings& settings) noexcept {
    return settings.effective_mode == KHAOZ_RENDER_SHADOW_MAP &&
           valid_shadow_layout({settings.resolution, settings.cascade_count});
}

bool valid_shadow_layout(const khaoz_render_shadow_layout& requested) noexcept {
    return requested.cascade_count > 0 && requested.cascade_count <= KHAOZ_RENDER_MAX_CASCADES &&
           requested.resolution >= 256 && requested.resolution <= UINT32_MAX / requested.cascade_count;
}

directional_shadow_pass::atlas::atlas(gfx::device gpu, uint32_t tile_resolution, uint32_t column_count)
    : resolution(tile_resolution), count(column_count),
      color(gpu.create_texture({tile_resolution * column_count, tile_resolution, r32_float, render_target | sampled})),
      depth(gpu.create_texture({tile_resolution * column_count, tile_resolution, d32_float_s8_uint, depth_stencil})),
      framebuffer(gpu.create_framebuffer(std::array{color.borrow()}, depth.borrow())) {}

void directional_shadow_pass::atlas::abandon() noexcept {
    framebuffer.abandon();
    depth.abandon();
    color.abandon();
}

void directional_shadow_pass::depth_route::ensure(pass_context& context, gfx::buffer_handle uniforms,
                                                  bool alpha_masked) {
    if (pipeline != nullptr)
        return;
    const auto gpu = context.renderer.gpu;
    const auto stages =
        alpha_masked ? gfx::shader_stage::vertex | gfx::shader_stage::fragment : gfx::shader_stage::vertex;
    if (layout.borrow().id() == 0)
        layout = gpu.create_layout(std::array{gfx::layout_element{gfx::resource_kind::uniform_buffer, stages, true}});
    const uint32_t range = alpha_masked ? cascade_depth_slot_bytes : 64;
    cascade_set = gpu.create_set(layout.borrow(), std::array{gfx::resource_binding{uniforms.id(), 0, range}});
    const auto attributes = std::span{shadow_attributes}.first(alpha_masked ? shadow_attributes.size() : 12);
    const gfx::pipeline_desc description{.streams = shadow_streams,
                                         .attributes = attributes,
                                         .colors = atlas_colors,
                                         .depth = atlas_depth,
                                         .cull = alpha_masked ? gfx::cull_mode::none : gfx::cull_mode::front};
    pipeline = &context.pipeline({alpha_masked ? "shadow.cascade-cutout" : "shadow.cascade", {}}, description,
                                 layout.borrow());
}

void directional_shadow_pass::depth_route::abandon() noexcept {
    cascade_set.abandon();
    layout.abandon();
}

pass_access directional_shadow_pass::access(const pass_context& context) const {
    return {.writes = directional_shadow_target, .active = has_directional_shadow(context.frame.shadow)};
}

void directional_shadow_pass::configure(renderer_state& renderer, const khaoz_render_shadow_layout& requested) {
    if (atlas_ && atlas_->resolution == requested.resolution && atlas_->count == requested.cascade_count)
        return;

    auto replacement = std::make_unique<atlas>(renderer.gpu, requested.resolution, requested.cascade_count);
    if (sampler_.borrow().id() == 0)
        sampler_ = renderer.gpu.create_sampler({});
    auto bindings = renderer.rigid.bindings();
    bindings.publish(rigid_binding_owner::cascade, 7, {replacement->color.borrow().id()});
    bindings.publish(rigid_binding_owner::cascade, 8, {sampler_.borrow().id()});
    renderer.assets.replace_material_bindings(bindings);
    atlas_ = std::move(replacement);
    atlas_rendered_ = false;
}

void directional_shadow_pass::prepare(pass_context& context) {
    const auto& frame = context.frame;
    auto settings = frame.shadow;
    diagnostics_ = {};
    if (atlas_) {
        settings.resolution = atlas_->resolution;
        settings.cascade_count = atlas_->count;
    }
    const auto live =
        cascade_vec{frame.post.key_direction[0], frame.post.key_direction[1], frame.post.key_direction[2]};
    pending_light_ = held_light_;
    const auto fits = fit_directional_cascades(settings, frame.view, frame.shadow_capture, live, pending_light_);
    if (pending_light_) {
        diagnostics_.has_held_light = 1;
        std::ranges::copy(pending_light_->live, diagnostics_.held_light_direction);
    }
    receivers_ = pack_cascade_receivers(fits, settings);
    if (fits.count == 0)
        return;
    if (!atlas_)
        configure(context.renderer, {settings.resolution, settings.cascade_count});
    casters_.collect(frame.images.rigid, context.renderer.assets, settings.fused_transforms != 0);
    diagnostics_.cascade_count = fits.count;
    diagnostics_.caster_candidates = candidates_;
    if (atlas_rendered_) {
        diagnostics_.flags = KHAOZ_RENDER_SHADOW_HAD_PREVIOUS;
        if (matrix_changed(fits, previous_))
            diagnostics_.flags |= KHAOZ_RENDER_SHADOW_LIGHT_MATRIX_CHANGED;
        if (casters_.changed())
            diagnostics_.flags |= KHAOZ_RENDER_SHADOW_CASTER_DATA_CHANGED;
        if (diagnostics_.flags == KHAOZ_RENDER_SHADOW_HAD_PREVIOUS)
            return;
    }
    prepare_depth(context, fits, settings);
}

void directional_shadow_pass::prepare_depth(pass_context& context, const cascade_fits& fits,
                                            const khaoz_render_shadow_settings& settings) {
    const auto gpu = context.renderer.gpu;
    const auto& origin = context.frame.view.render_origin;
    casters_.cull(fits, settings, context.frame.shadow_capture, {origin[0], origin[1], origin[2]});
    diagnostics_.caster_candidates = casters_.candidates();
    pending_ = fits;
    pending_depth_image_ = depth_image_;
    pack_cascade_depth(pending_depth_image_, fits, settings.resolution, origin, settings.fused_transforms != 0);
    if (uniforms_.borrow().id() == 0)
        uniforms_ = gpu.create_buffer(sizeof(cascade_depth_image), gfx::buffer_usage::uniform);
    opaque_.ensure(context, uniforms_.borrow(), false);
    prepare_cutout_sets(context, fits.count);
    diagnostics_.flags |= KHAOZ_RENDER_SHADOW_RENDERED;
}

void directional_shadow_pass::prepare_cutout_sets(pass_context& context, uint32_t cascade_count) {
    cutout_sets_.clear();
    auto& renderer = context.renderer;
    const auto gpu = renderer.gpu;
    for (uint32_t cascade = 0; cascade < cascade_count; ++cascade)
        for (const auto& span : casters_.for_cascade(cascade)) {
            if (cutout_sets_.contains(span.key))
                continue;
            const auto mesh = renderer.assets.mesh_for_packet(span.key);
            if (!mesh || !mesh->cuts_out_shadow())
                continue;
            cutout_.ensure(context, uniforms_.borrow(), true);
            if (interior_.borrow().id() == 0) {
                interior_ = gpu.create_set(cutout_.pipeline->layout(2),
                                           std::array{gfx::resource_binding{renderer.rigid.placeholder(14).id()},
                                                      gfx::resource_binding{renderer.rigid.point_sampler().id()}});
            }
            cutout_sets_.emplace(
                span.key, gpu.create_set(cutout_.pipeline->layout(1),
                                         std::array{gfx::resource_binding{mesh->albedo.id()},
                                                    gfx::resource_binding{renderer.rigid.linear_sampler().id()}}));
        }
}

void directional_shadow_pass::draw_cascade(pass_context& context, uint32_t cascade) {
    const auto& commands = context.commands;
    const auto resolution = atlas_->resolution;
    const auto offset = cascade * cascade_depth_slot_bytes;
    commands.set_scissor(0, {cascade * resolution, 0, resolution, resolution});
    const auto spans = casters_.for_cascade(cascade);
    diagnostics_.rigid_span_counts[cascade] = static_cast<int32_t>(spans.size());
    const auto* route = &opaque_;
    route->pipeline->bind(commands, std::array{gfx::graphics_set_binding{0, route->cascade_set.borrow(), offset}});
    for (const auto& span : spans) {
        const auto mesh = context.renderer.assets.mesh_for_packet(span.key);
        if (!mesh)
            continue;
        const bool masked = mesh->cuts_out_shadow();
        const auto* next = masked ? &cutout_ : &opaque_;
        if (route != next) {
            route = next;
            route->pipeline->bind(commands,
                                  std::array{gfx::graphics_set_binding{0, route->cascade_set.borrow(), offset}});
            if (masked)
                commands.set_resource_set(2, interior_.borrow());
        }
        if (masked)
            commands.set_resource_set(1, cutout_sets_.at(span.key).borrow());
        commands.set_vertex_buffer(0, mesh->vertices);
        commands.set_vertex_buffer(1, buffers_.instances.storage.borrow());
        commands.set_index_buffer(mesh->indices, mesh->index_format);
        commands.draw_indexed(mesh->index_count, span.count, 0, 0, span.first);
        ++diagnostics_.rigid_draw_calls;
        diagnostics_.cascade_caster_counts[cascade] += static_cast<int32_t>(span.count);
        ++context.result.scene_draw_count;
        context.result.drawn_rigid_instance_count += span.count;
        context.result.rigid_triangle_count += uint64_t{mesh->index_count / 3U} * span.count;
    }
}

void directional_shadow_pass::record(pass_context& context) {
    if (diagnostics_.cascade_count == 0)
        return;
    if ((diagnostics_.flags & KHAOZ_RENDER_SHADOW_RENDERED) != 0) {
        const auto& commands = context.commands;
        upload(commands, uniforms_.borrow(), pending_depth_image_);
        commands.set_framebuffer(atlas_->framebuffer.borrow(), {.discard_depth = true, .discard_stencil = true});
        commands.clear_color(0, {1, 1, 1, 1});
        commands.clear_depth(1);
        for (uint32_t cascade = 0; cascade < pending_.count; ++cascade)
            draw_cascade(context, cascade);
        commands.set_full_scissor();
        ++context.result.recorded_pass_count;
        context.diagnostics.publish(KHAOZ_RENDER_DIAGNOSTIC_CASCADE_DEPTH_IMAGE,
                                    std::as_bytes(std::span{pending_depth_image_}));
    }
    context.diagnostics.publish(KHAOZ_RENDER_DIAGNOSTIC_CASCADE_RECEIVER_TAIL, std::as_bytes(std::span{receivers_}));
    context.diagnostics.publish(KHAOZ_RENDER_DIAGNOSTIC_DIRECTIONAL_SHADOW, std::as_bytes(std::span{&diagnostics_, 1}));
}

void directional_shadow_pass::publish() noexcept {
    held_light_ = pending_light_;
    if ((diagnostics_.flags & KHAOZ_RENDER_SHADOW_RENDERED) == 0)
        return;
    atlas_rendered_ = true;
    previous_ = pending_;
    casters_.commit();
    candidates_ = diagnostics_.caster_candidates;
    depth_image_ = pending_depth_image_;
}

void directional_shadow_pass::abandon() noexcept {
    for (auto& entry : cutout_sets_)
        entry.second.abandon();
    interior_.abandon();
    cutout_.abandon();
    opaque_.abandon();
    uniforms_.abandon();
    sampler_.abandon();
    if (atlas_)
        atlas_->abandon();
}

} // namespace khaoz::render
