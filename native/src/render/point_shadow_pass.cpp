#include "point_shadow_pass.hpp"

#include "p1_recording_passes.hpp"
#include "renderer_state.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <stdexcept>
#include <utility>

namespace khaoz::render {
namespace {

using enum gfx::vertex_format;
constexpr uint32_t face_bytes = sizeof(point_face_image);
constexpr std::array colors{gfx::color_attachment{gfx::pixel_format::r32_float}};
constexpr std::array streams{gfx::vertex_stream{64}, gfx::vertex_stream{128, 1}};
constexpr std::array<gfx::vertex_attribute, 12> caster_attributes{{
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
}};

frame_vec4 atlas_parameters(const point_shadow_atlas& atlas) noexcept {
    return {1.0F / static_cast<float>(atlas.width()), 1.0F / static_cast<float>(atlas.height()),
            static_cast<float>(atlas.shape.rows), static_cast<float>(point_shadow_faces)};
}

} // namespace

khaoz_render_point_shadow_layout point_shadow_pass::configure(renderer_state& renderer,
                                                              const khaoz_render_point_shadow_settings& settings) {
    const auto previous = atlases_.layout();
    const auto current = atlases_.configure(renderer, settings, history_);
    if (previous.face_resolution != current.face_resolution || previous.base_rows != current.base_rows) {
        previous_faces_.clear();
        face_image_.clear();
    }
    return current;
}

void point_shadow_pass::prepare(pass_context& context) {
    const auto& frame = context.frame;
    const auto& points = frame.images.point_lights;
    const auto* base = atlases_.get(false);
    const auto* transient = atlases_.get(true);
    base_cleared_ = base != nullptr && base->cleared;
    transient_cleared_ = transient != nullptr && transient->cleared;
    if (base && !points.requests.empty())
        casters_.collect(frame.images.rigid, context.renderer.assets, points.fused);
    schedule_.prepare(history_, frame.view, frame.point_shadow, points.requests, casters_,
                      transient ? transient->shape.rows : 0U);
    prepare_receivers(frame);
    if (schedule_.rows().empty())
        return;
    ensure_pipelines(context);
    prepare_draws(context);
}

void point_shadow_pass::ensure_pipelines(pass_context& context) {
    if (caster_pipeline_ != nullptr)
        return;
    if (layout_.borrow().id() == 0) {
        const auto stages = gfx::shader_stage::vertex | gfx::shader_stage::fragment;
        layout_ = context.renderer.gpu.create_layout(
            std::array{gfx::layout_element{gfx::resource_kind::uniform_buffer, stages, true}});
    }
    const auto format = gfx::pixel_format::d32_float_s8_uint;
    const gfx::pipeline_desc caster{.streams = streams,
                                    .attributes = caster_attributes,
                                    .colors = colors,
                                    .depth = gfx::depth_attachment{format, true, true, gfx::compare::less_equal}};
    const gfx::pipeline_desc clear{.colors = colors,
                                   .depth = gfx::depth_attachment{format, true, true, gfx::compare::always}};
    clear_pipeline_ = &context.pipeline({"shadow.point-clear", {}}, clear, layout_.borrow());
    caster_pipeline_ = &context.pipeline({"shadow.point", {}}, caster, layout_.borrow());
}

void point_shadow_pass::prepare_draws(pass_context& context) {
    constexpr std::size_t capacity_limit = UINT32_MAX / face_bytes;
    const auto& rows = schedule_.rows();
    if (rows.size() > capacity_limit / point_shadow_faces)
        throw std::length_error("The point shadow face image exceeds the GPU buffer limit");
    face_image_ = previous_faces_;
    const auto count = rows.size() * point_shadow_faces;
    if (face_image_.size() < count)
        face_image_.resize(std::max(count, std::min(capacity_limit, face_image_.size() * 2)));

    const auto bytes = static_cast<uint32_t>(face_image_.size() * face_bytes);
    const auto gpu = context.renderer.gpu;
    if (bytes > uniform_bytes_) {
        auto buffer = gpu.create_buffer(bytes, gfx::buffer_usage::uniform);
        auto set =
            gpu.create_set(layout_.borrow(), std::array{gfx::resource_binding{buffer.borrow().id(), 0, face_bytes}});
        face_set_ = std::move(set);
        uniform_ = std::move(buffer);
        uniform_bytes_ = bytes;
    }
    spans_.clear();
    draw_rows_.clear();
    const auto& frame = context.frame;
    const auto origin = xyz(frame.view.render_origin);
    for (const auto& row : rows) {
        const auto& request = schedule_.requests()[row.request];
        const auto* atlas = atlases_.get(row.transient);
        const auto offset = draw_rows_.size() * point_shadow_faces;
        for (uint32_t face = 0; face < point_shadow_faces; ++face) {
            const point_face_cell cell{face, row.row, atlas->shape.rows, atlas->shape.resolution};
            face_image_[offset + face] = pack_point_shadow_face(
                request.relative, cell, origin, frame.point_shadow.projection_scale, frame.images.point_lights.fused);
        }
        const auto first = spans_.size();
        casters_.append_spans(request.absolute, row.layer, spans_);
        draw_rows_.push_back({first, spans_.size()});
    }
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

void point_shadow_pass::record(pass_context& context) {
    if (!schedule_.rows().empty()) {
        const auto& commands = context.commands;
        commands.update_buffer(uniform_.borrow(), 0, std::as_bytes(std::span{face_image_}));
        record_atlas_rows(context);
        context.diagnostics.publish(KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_FACES, std::as_bytes(std::span{face_image_}));
        ++context.result.recorded_pass_count;
    }
    if (!lights_.empty()) {
        context.diagnostics.publish(KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_RECEIVERS,
                                    std::as_bytes(std::span{receivers_}));
        context.diagnostics.publish(KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_LIGHTS, std::as_bytes(std::span{lights_}));
    }
    context.diagnostics.publish(KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW,
                                std::as_bytes(std::span{&schedule_.diagnostics, 1}));
}

void point_shadow_pass::record_atlas_rows(pass_context& context) {
    const auto& commands = context.commands;
    const auto& rows = schedule_.rows();
    const point_shadow_atlas* active = nullptr;
    uint32_t offset = 0;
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
        const auto size = atlas->shape.resolution;
        const auto y = row.row * size;
        commands.set_pipeline(clear_pipeline_->pipeline());
        commands.set_scissor(0, {0, y, atlas->width(), size});
        commands.set_resource_set(0, face_set_.borrow());
        commands.draw(3);

        const auto& draw = draw_rows_[index];
        for (uint32_t face = 0; face < point_shadow_faces; ++face, offset += face_bytes) {
            if (draw.first_span == draw.end_span)
                continue;
            commands.set_pipeline(caster_pipeline_->pipeline());
            commands.set_scissor(0, {face * size, y, size, size});
            commands.set_resource_set(0, face_set_.borrow(), offset);
            commands.set_vertex_buffer(1, buffers_.instances.storage.borrow());
            for (std::size_t i = draw.first_span; i < draw.end_span; ++i) {
                const auto& span = spans_[i];
                commands.set_vertex_buffer(0, span.mesh.vertices);
                commands.set_index_buffer(span.mesh.indices, span.mesh.index_format);
                commands.draw_indexed(span.mesh.index_count, span.count, 0, 0, span.first);
                ++schedule_.diagnostics.face_draws;
                schedule_.diagnostics.transient_rigid_draws += static_cast<uint32_t>(row.transient);
            }
        }
    }
    commands.set_full_scissor();
}

void point_shadow_pass::publish() noexcept {
    history_ = schedule_.history();
    if (!schedule_.rows().empty()) {
        previous_faces_.swap(face_image_);
        if (auto* base = atlases_.get(false))
            base->cleared = base_cleared_;
        if (auto* transient = atlases_.get(true))
            transient->cleared = transient_cleared_;
    }
}

void point_shadow_pass::abandon() noexcept {
    face_set_.abandon();
    uniform_.abandon();
    layout_.abandon();
    atlases_.abandon();
}

} // namespace khaoz::render
