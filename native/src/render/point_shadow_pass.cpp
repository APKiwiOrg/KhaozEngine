#include "point_shadow_pass.hpp"

#include "foliage_pass.hpp"
#include "interior_cut_pass.hpp"
#include "p1_recording_passes.hpp"
#include "renderer_state.hpp"
#include "rigid_run_draws.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <stdexcept>
#include <utility>

namespace khaoz::render {
namespace {

frame_vec4 atlas_parameters(const point_shadow_atlas& atlas) noexcept {
    return {1.0F / static_cast<float>(atlas.width()), 1.0F / static_cast<float>(atlas.height()),
            static_cast<float>(atlas.shape.rows), static_cast<float>(point_shadow_faces)};
}

} // namespace

khaoz_render_point_shadow_layout point_shadow_pass::configure(renderer_state& renderer, frame_pipeline_cache& cache,
                                                              const khaoz_render_point_shadow_settings& settings) {
    return atlases_.configure(renderer, cache, settings, history_, skins_);
}

void point_shadow_pass::prepare(pass_context& context) {
    const auto& frame = context.frame;
    const auto& points = frame.images.point_lights;
    const auto* base = atlases_.get(false);
    const auto* transient = atlases_.get(true);
    base_cleared_ = base != nullptr && base->cleared;
    transient_cleared_ = transient != nullptr && transient->cleared;
    casters_.foliage().forget_released(context.renderer.assets.foliage());
    if (base && !points.requests.empty())
        casters_.collect(frame.images.rigid, foliage_.casting(), context.renderer.assets, context.meshes,
                         {.fused_transforms = points.fused,
                          .terrain_casts = frame.shadow.terrain_casts_shadows != 0,
                          .interior_version = interiors_.version()});
    schedule_.prepare(history_, frame.view, frame.point_shadow, points.requests, casters_,
                      transient ? transient->shape.rows : 0U, frame.images.skins.lights);
    schedule_.finish(atlases_.ensure_faces(static_cast<uint32_t>(schedule_.rows().size())));
    prepare_receivers(frame);
    if (schedule_.rows().empty())
        return;
    prepare_draws(context);
}

void point_shadow_pass::prepare_draws(pass_context& context) {
    const auto& rows = schedule_.rows();
    auto image = atlases_.faces().prepare();
    spans_.clear();
    draw_rows_.clear();
    auto& plants = casters_.foliage();
    plants.begin_rows();
    skins_.begin_rows();
    const auto& frame = context.frame;
    const auto origin = xyz(frame.view.render_origin);
    for (const auto& row : rows) {
        const auto& request = schedule_.requests()[row.request];
        const auto* atlas = atlases_.get(row.transient);
        const auto offset = draw_rows_.size() * point_shadow_faces;
        for (uint32_t face = 0; face < point_shadow_faces; ++face) {
            const point_face_cell cell{face, row.row, atlas->shape.rows, atlas->shape.resolution};
            image[offset + face] = pack_point_shadow_face(
                request.relative, cell, origin, frame.point_shadow.projection_scale, frame.images.point_lights.fused);
            frame.images.interior.write(std::span{image[offset + face]}.subspan<point_face_interior_offset, 8>());
        }
        const auto first = spans_.size();
        const auto light = request.source->index;
        const auto seen = casters_.append_spans(request.absolute, row.layer, spans_);
        draw_rows_.push_back({first, spans_.size(), plants.add_row(seen, light),
                              row.skins ? skins_.add_row(context, light) : point_shadow_skins::row{}});
    }
    plants.prepare(context, atlases_.pipelines());
    skins_.prepare(context);
}

void point_shadow_pass::bind_shared_rows(pass_context& context) {
    if (!schedule_.rows().empty())
        atlases_.bind_interior(context);
}

void point_shadow_pass::prepare_receivers(const prepared_frame& frame) {
    lights_.clear();
    if (!schedule_.has_receivers())
        return;

    const auto& settings = frame.point_shadow;
    const frame_vec4 missing{-1.0F, settings.bias, settings.slope_bias, -1.0F};
    lights_ = frame.images.point_lights.records;
    for (auto& light : lights_)
        light.shadow_params = missing;
    const auto& history = schedule_.history();
    for (const auto& request : schedule_.requests()) {
        if (request.row < 0 || !history.slots.at(request.row).rendered)
            continue;
        auto& params = lights_[request.source->index].shadow_params;
        params[0] = static_cast<float>(request.row);
        params[3] = static_cast<float>(request.transient_row);
    }

    for (std::size_t i = 0; i < 16; ++i) {
        const auto& params = i < lights_.size() ? lights_[i].shadow_params : missing;
        std::ranges::copy(params, std::span{receivers_}.subspan(i * 4, 4).begin());
    }
    const auto* base = atlases_.get(false);
    const auto* transient = atlases_.get(true);
    std::ranges::copy(atlas_parameters(*base), receivers_.begin() + 64);
    const frame_vec4 filter{static_cast<float>(settings.filter), settings.light_size, settings.max_penumbra,
                            static_cast<float>(base->shape.resolution)};
    std::ranges::copy(filter, receivers_.begin() + 68);
    std::ranges::copy(transient ? atlas_parameters(*transient) : frame_vec4{}, receivers_.begin() + 72);
}

void point_shadow_pass::record(record_context& context) {
    if (!schedule_.rows().empty()) {
        const auto& commands = context.commands;
        const auto& faces = atlases_.faces();
        const auto bytes = std::as_bytes(faces.image());
        commands.update_buffer(faces.buffer(), 0, bytes);
        casters_.foliage().upload_plants(context);
        skins_.upload_slots(context);
        record_atlas_rows(context);
        casters_.foliage().keep_runs(context);
        context.diagnostics.keep_upload(KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_FACES, bytes);
        ++context.result.recorded_pass_count;
    }
    if (!lights_.empty()) {
        context.diagnostics.keep_upload(KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_RECEIVERS,
                                        std::as_bytes(std::span{receivers_}));
        context.diagnostics.keep_upload(KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_LIGHTS, std::as_bytes(std::span{lights_}));
    }
    context.diagnostics.point_shadow = schedule_.diagnostics;
    if (atlases_.face_status_changed())
        context.diagnostics.point_shadow_layout = atlases_.recorded_layout();
}

void point_shadow_pass::record_atlas_rows(pass_context& context) {
    const auto& commands = context.commands;
    const auto& rows = schedule_.rows();
    const point_shadow_atlas* active = nullptr;
    uint32_t offset = 0;
    const auto& pipelines = atlases_.pipelines();
    const auto face_set = atlases_.faces().set();
    for (std::size_t index = 0; index < rows.size(); ++index) {
        const auto& row = rows[index];
        const auto* atlas = atlases_.get(row.transient);
        if (active != atlas) {
            if (active)
                commands.set_full_scissor();
            commands.set_framebuffer(atlas->framebuffer.borrow());
            active = atlas;
            auto& cleared = row.transient ? transient_cleared_ : base_cleared_;
            if (!cleared) {
                commands.clear_color(0, {1, 1, 1, 1});
                commands.clear_depth(1.0F);
                cleared = true;
            }
        }
        if (!row.transient) {
            // The host can submit a refused list, so the row is unknown until this record publishes.
            auto& kept = history_.slots.at(static_cast<int>(row.row));
            kept.dirty = true;
            kept.rendered = false;
        }
        const auto size = atlas->shape.resolution;
        const auto y = row.row * size;
        commands.set_pipeline(pipelines.clear());
        commands.set_scissor(0, {0, y, atlas->width(), size});
        commands.set_resource_set(0, face_set);
        commands.draw(3);
        ++context.result.recorded_draw_count;

        auto& counts = schedule_.diagnostics;
        auto& skinned_draws = row.transient                                   ? counts.transient_skinned_draws
                              : schedule_.requests()[row.request].is_static() ? counts.fallback_skinned_draws
                                                                              : counts.dynamic_skinned_draws;
        for (uint32_t face = 0; face < point_shadow_faces; ++face, offset += point_shadow_face_ring::face_bytes) {
            commands.set_scissor(0, {face * size, y, size, size});
            const auto [rigid, plants, skinned] = draw_face(context, draw_rows_[index], {0, face_set, offset});
            context.result.recorded_draw_count += rigid + plants + skinned;
            counts.face_draws += rigid + plants + skinned;
            context.diagnostics.foliage_shadow.point_draw_count += plants;
            counts.transient_rigid_draws += row.transient ? rigid : 0U;
            skinned_draws += skinned;
        }
    }
    commands.set_full_scissor();
}

point_shadow_pass::face_draws point_shadow_pass::draw_face(pass_context& context, const draw_row& row,
                                                           gfx::graphics_set_binding face) const {
    const auto& commands = context.commands;
    const auto& pipelines = atlases_.pipelines();
    const auto spans = std::span{spans_}.subspan(row.first_span, row.end_span - row.first_span);
    if (!spans.empty())
        commands.set_vertex_buffer(1, buffers_.instances.storage.borrow());
    auto bound = shadow_cast_kind::none;
    rigid_geometry_binding geometry;
    for (const auto& span : spans) {
        if (span.kind != bound) {
            pipelines.bind_caster(commands, span.kind, face);
            bound = span.kind;
        }
        const auto& mesh = *context.meshes[span.run];
        geometry.bind(commands, mesh);
        commands.draw_indexed(mesh.index_count, span.count, 0, 0, span.first);
    }
    const auto plants = casters_.foliage().draw(context, row.plants, pipelines, face);
    return {static_cast<uint32_t>(spans.size()), plants, skins_.draw(context, row.skins, pipelines, face)};
}

void point_shadow_pass::publish() noexcept {
    history_ = schedule_.history();
    casters_.foliage().publish();
    atlases_.publish_face_status();
    if (!schedule_.rows().empty()) {
        skins_.publish();
        atlases_.faces().publish();
        if (auto* base = atlases_.get(false))
            base->cleared = base_cleared_;
        if (auto* transient = atlases_.get(true))
            transient->cleared = transient_cleared_;
    }
}

void point_shadow_pass::discard() noexcept {
    casters_.foliage().discard();
    skins_.discard();
}

void point_shadow_pass::abandon() noexcept {
    casters_.foliage().abandon();
    skins_.abandon();
    atlases_.abandon();
}

} // namespace khaoz::render
