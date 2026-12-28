#include "directional_shadow_pass.hpp"

#include "interior_cut_pass.hpp"
#include "p1_recording_passes.hpp"
#include "renderer_state.hpp"
#include "rigid_run_draws.hpp"

#include <algorithm>

namespace khaoz::render {
namespace {

using enum gfx::pixel_format;
using enum gfx::texture_usage;
using enum khaoz_render_shadow_pass_flags;

bool matrix_changed(const cascade_fits& current, const cascade_fits& previous) {
    if (current.count != previous.count)
        return true;
    return !std::ranges::equal(std::span{current.matrices}.first(current.count),
                               std::span{previous.matrices}.first(previous.count));
}

cascade_vec live_light(const khaoz_render_post_settings& post) noexcept {
    return {post.key_direction[0], post.key_direction[1], post.key_direction[2]};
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

khaoz_render_shadow_settings
directional_shadow_pass::with_live_layout(khaoz_render_shadow_settings settings) const noexcept {
    if (atlas_) {
        settings.resolution = atlas_->resolution;
        settings.cascade_count = atlas_->count;
    }
    return settings;
}

cascade_fits directional_shadow_pass::fits_for(const frame_packet& packet) const {
    if (!has_directional_shadow(packet.shadow))
        return {};
    auto light = held_light_;
    return fit_directional_cascades(with_live_layout(packet.shadow), packet.view, packet.shadow_capture,
                                    live_light(packet.post), light);
}

void directional_shadow_pass::prepare(pass_context& context) {
    const auto& frame = context.frame;
    const auto settings = with_live_layout(frame.shadow);
    diagnostics_ = {};
    pending_light_ = held_light_;
    const auto fits =
        fit_directional_cascades(settings, frame.view, frame.shadow_capture, live_light(frame.post), pending_light_);
    if (pending_light_) {
        diagnostics_.has_held_light = 1;
        std::ranges::copy(pending_light_->live, diagnostics_.held_light_direction);
    }
    receivers_ = pack_cascade_receivers(fits, settings);
    if (fits.count == 0)
        return;
    if (!atlas_)
        configure(context.renderer, {settings.resolution, settings.cascade_count});
    casters_.collect(frame.images.rigid, context.meshes, settings);
    diagnostics_.cascade_count = fits.count;
    diagnostics_.caster_candidates = candidates_;
    diagnostics_.skinned_caster_count = frame.images.skins.caster_count;
    // A pose is not compared, so a skin draws the atlas again while it casts, and once more to lift its shadow off.
    if (diagnostics_.skinned_caster_count != 0)
        diagnostics_.flags = KHAOZ_RENDER_SHADOW_ANY_SKINNED_CASTER;
    else if (holds_skins_)
        diagnostics_.flags = KHAOZ_RENDER_SHADOW_SKINNED_CASTERS_CLEARED;
    if (atlas_rendered_) {
        diagnostics_.flags |= KHAOZ_RENDER_SHADOW_HAD_PREVIOUS;
        if (matrix_changed(fits, previous_))
            diagnostics_.flags |= KHAOZ_RENDER_SHADOW_LIGHT_MATRIX_CHANGED;
        if (casters_.changed() || interior_version_ != interiors_.version())
            diagnostics_.flags |= KHAOZ_RENDER_SHADOW_CASTER_DATA_CHANGED;
        if (diagnostics_.flags == KHAOZ_RENDER_SHADOW_HAD_PREVIOUS && !foliage_.redraws())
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
    for (uint32_t cascade = 0; cascade < fits.count; ++cascade)
        context.frame.images.interior.write(
            std::span{pending_depth_image_}
                .subspan(cascade * (cascade_depth_slot_bytes / sizeof(float)) + cascade_interior_offset)
                .first<8>());
    if (uniforms_.borrow().id() == 0)
        uniforms_ = gpu.create_buffer(sizeof(cascade_depth_image), gfx::buffer_usage::uniform);
    prepare_routes(context, fits.count);
    skins_.prepare(context, pending_depth_image_, fits.count);
    foliage_.prepare(context, fits, pending_depth_image_);
    diagnostics_.flags |= KHAOZ_RENDER_SHADOW_RENDERED;
}

void directional_shadow_pass::prepare_routes(pass_context& context, uint32_t cascade_count) {
    routes_.ensure(context, cascade_route::opaque, uniforms_.borrow());
    for (uint32_t cascade = 0; cascade < cascade_count; ++cascade)
        for (const auto& span : casters_.for_cascade(cascade)) {
            const auto& mesh = *context.meshes[span.run];
            const auto route = route_for(span.kind, mesh.cuts_out_shadow());
            routes_.ensure(context, route, uniforms_.borrow());
            if (cuts_out(route) && !cutouts_.contains(span.run))
                cutouts_.emplace(span.run, routes_.create_albedo_set(context, route, mesh.albedo));
        }
    const auto& skins = context.frame.images.skins;
    for (const auto& skin : skins.skins)
        if (skins.deforms_on_cpu && skin.casts())
            routes_.ensure(context, skin_route(skin), uniforms_.borrow());
}

void directional_shadow_pass::bind_shared_rows(pass_context& context) {
    if ((diagnostics_.flags & KHAOZ_RENDER_SHADOW_RENDERED) != 0)
        routes_.bind_interior(context);
}

void directional_shadow_pass::scissor_to(const gfx::recorder& commands, uint32_t cascade) const {
    const auto resolution = atlas_->resolution;
    commands.set_scissor(0, {cascade * resolution, 0, resolution, resolution});
}

void directional_shadow_pass::draw_cascade(pass_context& context, uint32_t cascade) {
    const auto& commands = context.commands;
    scissor_to(commands, cascade);
    const auto spans = casters_.for_cascade(cascade);
    diagnostics_.rigid_span_counts[cascade] = static_cast<int32_t>(spans.size());
    auto bound = cascade_route::opaque;
    routes_.bind(commands, bound, cascade);
    if (!spans.empty())
        commands.set_vertex_buffer(1, buffers_.instances.storage.borrow());
    gfx::set_handle cutout;
    rigid_geometry_binding geometry;
    for (const auto& span : spans) {
        const auto* mesh = context.meshes[span.run];
        const auto route = route_for(span.kind, mesh->cuts_out_shadow());
        if (route != bound) {
            routes_.bind(commands, route, cascade);
            bound = route;
            cutout = {};
        }
        if (cuts_out(route)) {
            const auto set = cutouts_.at(span.run).borrow();
            if (set.id() != cutout.id()) {
                commands.set_resource_set(1, set);
                cutout = set;
            }
        }
        geometry.bind(commands, *mesh);
        commands.draw_indexed(mesh->index_count, span.count, 0, 0, span.first);
        ++diagnostics_.rigid_draw_calls;
        diagnostics_.cascade_caster_counts[cascade] += static_cast<int32_t>(span.count);
        ++context.result.scene_draw_count;
        context.result.drawn_rigid_instance_count += span.count;
        context.result.rigid_triangle_count += uint64_t{mesh->index_count / 3U} * span.count;
    }
    diagnostics_.skinned_draw_calls += skins_.draw_deformed(context, routes_, bound, cascade);
}

void directional_shadow_pass::record(record_context& context) {
    if (diagnostics_.cascade_count == 0)
        return;
    if ((diagnostics_.flags & KHAOZ_RENDER_SHADOW_RENDERED) != 0) {
        const auto& commands = context.commands;
        const auto counted = context.result.scene_draw_count;
        // The host can submit a refused list, so the atlas is unknown until this record publishes.
        atlas_rendered_ = false;
        upload(commands, uniforms_.borrow(), pending_depth_image_);
        skins_.upload_slots(context);
        foliage_.upload_slots(context);
        commands.set_framebuffer(atlas_->framebuffer.borrow(), {.discard_depth = true, .discard_stencil = true});
        commands.clear_color(0, {1, 1, 1, 1});
        commands.clear_depth(1);
        for (uint32_t cascade = 0; cascade < pending_.count; ++cascade)
            draw_cascade(context, cascade);
        for (uint32_t cascade = 0; cascade < pending_.count; ++cascade) {
            scissor_to(commands, cascade);
            foliage_.draw(context, cascade);
        }
        for (uint32_t cascade = 0; cascade < pending_.count; ++cascade) {
            scissor_to(commands, cascade);
            diagnostics_.skinned_draw_calls += skins_.draw_posed(context, cascade);
        }
        commands.set_full_scissor();
        context.result.recorded_draw_count += context.result.scene_draw_count - counted;
        ++context.result.recorded_pass_count;
        context.diagnostics.keep_upload(KHAOZ_RENDER_DIAGNOSTIC_CASCADE_DEPTH_IMAGE,
                                        std::as_bytes(std::span{pending_depth_image_}));
        foliage_.keep_calls(context);
    }
    context.diagnostics.keep_upload(KHAOZ_RENDER_DIAGNOSTIC_CASCADE_RECEIVER_TAIL,
                                    std::as_bytes(std::span{receivers_}));
    context.diagnostics.directional_shadow = diagnostics_;
}

void directional_shadow_pass::publish() noexcept {
    cutouts_.clear();
    held_light_ = pending_light_;
    if ((diagnostics_.flags & KHAOZ_RENDER_SHADOW_RENDERED) == 0)
        return;
    atlas_rendered_ = true;
    holds_skins_ = diagnostics_.skinned_caster_count != 0;
    skins_.publish();
    foliage_.publish();
    previous_ = pending_;
    casters_.commit();
    interior_version_ = interiors_.version();
    candidates_ = diagnostics_.caster_candidates;
    depth_image_ = pending_depth_image_;
}

void directional_shadow_pass::discard() noexcept {
    cutouts_.clear();
    skins_.discard();
    foliage_.discard();
}

recorded_lut directional_shadow_pass::rendered_atlas() const noexcept {
    if (!atlas_rendered_)
        return {};
    return {atlas_->color.borrow(), {atlas_->resolution * atlas_->count, atlas_->resolution, r32_float, render_target}};
}

void directional_shadow_pass::abandon() noexcept {
    for (auto& [_, set] : cutouts_)
        set.abandon();
    routes_.abandon();
    skins_.abandon();
    foliage_.abandon();
    uniforms_.abandon();
    sampler_.abandon();
    if (atlas_)
        atlas_->abandon();
}

} // namespace khaoz::render
