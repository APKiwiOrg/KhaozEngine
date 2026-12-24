#include "water_caustic_pass.hpp"

#include "p1_recording_passes.hpp"
#include "renderer_state.hpp"

#include <algorithm>
#include <array>
#include <span>
#include <utility>

namespace khaoz::render {
namespace {

using enum gfx::pixel_format;
using enum gfx::texture_usage;

constexpr uint32_t map_row = 16;
constexpr uint32_t sampler_row = 17;
constexpr uint32_t quad_vertices = 6;
constexpr uint32_t patch_vertices = water_caustic_images::patch_cells * water_caustic_images::patch_cells * 6;
constexpr uint32_t draws_per_body = 3;

constexpr std::array replacing{gfx::color_attachment{rgba16_float}};
constexpr std::array adding{gfx::color_attachment{.format = rgba16_float,
                                                  .blend = true,
                                                  .destination_color = gfx::blend_factor::one,
                                                  .destination_alpha = gfx::blend_factor::one}};
constexpr std::array patch_stream{gfx::vertex_stream{sizeof(frame_vec3), 1}};
constexpr std::array patch_attribute{gfx::vertex_attribute{0, 0, gfx::vertex_format::float3}};
constexpr std::array slot_uniform{dynamic_uniform{0, 0}};

gfx::rect layer_area(uint32_t layer, uint32_t texels) noexcept { return {layer * texels, 0, texels, texels}; }

} // namespace

water_caustic_atlases::water_caustic_atlases(gfx::device gpu, uint32_t layer_count)
    : layers(layer_count),
      field(gpu.create_texture({layer_count * field_texels, field_texels, rgba16_float, render_target | sampled})),
      map(gpu.create_texture({layer_count * map_texels, map_texels, rgba16_float, render_target | sampled})),
      field_target(gpu.create_framebuffer(std::array{field.borrow()})),
      map_target(gpu.create_framebuffer(std::array{map.borrow()})) {}

void water_caustic_atlases::abandon() noexcept {
    map_target.abandon();
    field_target.abandon();
    map.abandon();
    field.abandon();
}

pass_access water_caustic_pass::access(const pass_context& context) const {
    return {.active = context.frame.images.caustics.plan.counts().opted_in_planes != 0};
}

void water_caustic_pass::prepare(pass_context& context) {
    const auto& caustics = context.frame.images.caustics;
    if (caustics.atlas_layers > layers())
        pending_ = std::make_unique<water_caustic_atlases>(context.renderer.gpu, caustics.atlas_layers);
    draws_ = !caustics.slots.empty();
    if (draws_)
        prepare_draws(context);
    if (!pending_)
        return;
    if (live_)
        context.targets.passes().release_sets_naming(std::array{live_->field.borrow().id()});
    rows_ = &context.renderer.rigid.bindings();
    recorded_row_ = rows_->shared(map_row);
    rows_->publish(rigid_binding_owner::water, map_row, {pending_->map.borrow().id()});
}

void water_caustic_pass::prepare_draws(pass_context& context) {
    const auto& caustics = context.frame.images.caustics;
    const auto pipeline = [&](std::string_view id, const gfx::pipeline_desc& description) {
        return &context.pipeline({id, {}, slot_uniform}, description);
    };
    field_.pipeline = pipeline(field_.id, {.colors = replacing});
    subtract_.pipeline = pipeline(subtract_.id, {.colors = adding});
    sheet_.pipeline = pipeline(sheet_.id, {.streams = patch_stream, .attributes = patch_attribute, .colors = adding});
    slots_.reserve(context, caustics.slots.size());
    // A body whose patches all lie outside the window still draws its quads.
    instances_.reserve(context, std::max(caustics.instances.size(), std::size_t{1}));

    const gfx::resource_binding slot{slots_.buffer().id(), 0, sizeof(water_caustic_slot)};
    auto& passes = context.targets.passes();
    for (auto* program : {&field_, &subtract_})
        program->set = passes.resource_set(program->id, program->pipeline->layout(0), std::array{slot});
    sheet_.set = passes.resource_set(sheet_.id, sheet_.pipeline->layout(0),
                                     std::array{slot, gfx::resource_binding{atlases().field.borrow().id()},
                                                context.renderer.rigid.bindings().shared(sampler_row)});
}

void water_caustic_pass::record(pass_context& context) {
    const auto& caustics = context.frame.images.caustics;
    auto counts = caustics.plan.counts();
    std::ranges::copy(context.frame.images.lighting.caustic_window, counts.receiver_window);
    context.diagnostics.publish(KHAOZ_RENDER_DIAGNOSTIC_WATER_CAUSTICS, std::as_bytes(std::span{&counts, 1}));
    if (!draws_)
        return;
    // The host can submit the list of a refused record, which has then drawn over the recorded atlases.
    if (!pending_)
        live_->drawn = false;
    const auto& commands = context.commands;
    upload(commands, slots_.buffer(), caustics.slots);
    if (!caustics.instances.empty())
        upload(commands, instances_.buffer(), caustics.instances);
    draw_field(context);
    draw_map(context);
    commands.set_full_scissor();

    const auto draws = static_cast<uint32_t>(caustics.slots.size()) * draws_per_body;
    context.result.scene_draw_count += draws;
    context.result.recorded_draw_count += draws;
    ++context.result.recorded_pass_count;
}

void water_caustic_pass::draw_field(const pass_context& context) const {
    const auto& commands = context.commands;
    commands.set_framebuffer(atlases().field_target.borrow());
    commands.clear_color(0, {});
    uint32_t slot = 0;
    for (const auto& body : context.frame.images.caustics.plan.bodies()) {
        commands.set_scissor(0, layer_area(body.layer, water_caustic_atlases::field_texels));
        field_.pipeline->bind(commands, std::array{gfx::graphics_set_binding{0, field_.set, slot}});
        commands.draw(quad_vertices);
        slot += sizeof(water_caustic_slot);
    }
}

void water_caustic_pass::draw_map(const pass_context& context) const {
    const auto& commands = context.commands;
    const auto& caustics = context.frame.images.caustics;
    commands.set_framebuffer(atlases().map_target.borrow());
    commands.clear_color(0, {1, 1, 1, 1});
    uint32_t slot = 0;
    for (std::size_t i = 0; i < caustics.patches.size(); ++i) {
        commands.set_scissor(0, layer_area(caustics.plan.bodies()[i].layer, water_caustic_atlases::map_texels));
        // The sheet adds its light to a rectangle without its unit, so ground that no sheet covers keeps one.
        subtract_.pipeline->bind(commands, std::array{gfx::graphics_set_binding{0, subtract_.set, slot}});
        commands.draw(quad_vertices);
        if (const auto& patches = caustics.patches[i]; patches.count != 0) {
            sheet_.pipeline->bind(commands, std::array{gfx::graphics_set_binding{0, sheet_.set, slot}});
            commands.set_vertex_buffer(0, instances_.buffer());
            commands.draw(patch_vertices, patches.count, 0, patches.first);
        }
        slot += sizeof(water_caustic_slot);
    }
}

void water_caustic_pass::publish() noexcept {
    slots_.publish();
    instances_.publish();
    if (pending_)
        live_ = std::move(pending_);
    if (draws_)
        live_->drawn = true;
    rows_ = nullptr;
}

void water_caustic_pass::discard() noexcept {
    slots_.discard();
    instances_.discard();
    if (rows_ != nullptr)
        rows_->publish(rigid_binding_owner::water, map_row, recorded_row_);
    rows_ = nullptr;
    pending_.reset();
}

recorded_lut water_caustic_pass::drawn_atlas(uint32_t kind) const noexcept {
    if (!live_ || !live_->drawn)
        return {};
    const bool map = kind == KHAOZ_RENDER_DIAGNOSTIC_WATER_CAUSTIC_MAP;
    const auto texels = map ? water_caustic_atlases::map_texels : water_caustic_atlases::field_texels;
    return {(map ? live_->map : live_->field).borrow(), {live_->layers * texels, texels, rgba16_float, render_target}};
}

void water_caustic_pass::abandon() noexcept {
    slots_.abandon();
    instances_.abandon();
    for (auto* atlases : {live_.get(), pending_.get()})
        if (atlases != nullptr)
            atlases->abandon();
}

} // namespace khaoz::render
