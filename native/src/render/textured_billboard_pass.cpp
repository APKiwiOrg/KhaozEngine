#include "textured_billboard_pass.hpp"

#include "billboard_vertex_layout.hpp"
#include "p1_recording_passes.hpp"
#include "renderer_state.hpp"
#include "transparent_model_pipeline.hpp"

#include <algorithm>
#include <array>
#include <cstdint>
#include <span>

namespace khaoz::render {
namespace {

constexpr std::array fog_uniform{dynamic_uniform{0, 0}};
constexpr model_programs programs{"effects.textured-billboard", "effects.textured-billboard-motion", fog_uniform};

struct textured_fog_slot {
    std::array<float, 16> matrix;
    std::array<float, 4> lanes;
    std::array<float, 44> padding;
};

static_assert(sizeof(textured_fog_slot) == 256);
constexpr uint32_t uniform_payload = 80;

} // namespace

pass_access textured_billboard_pass::access(const pass_context& context) const {
    const auto& assets = context.renderer.assets;
    const bool draws = std::ranges::any_of(context.frame.images.textured_billboards.runs, [&](const auto& run) {
        return assets.texture_for_packet(run.texture_key).id() != 0;
    });
    return draws ? transparent_model_access(context, true) : pass_access{.active = !cached_textures_.empty()};
}

void textured_billboard_pass::remove_unpublished(pass_context& context) {
    retired_images_.clear();
    retired_keys_.clear();
    for (const auto& [key, image] : cached_textures_) {
        if (context.renderer.assets.texture_for_packet(key).id() == image.id())
            continue;
        retired_keys_.push_back(key);
        retired_images_.push_back(image.id());
    }
    if (!retired_images_.empty())
        context.targets.passes().release_sets_naming(retired_images_);
}

void textured_billboard_pass::prepare(pass_context& context) {
    remove_unpublished(context);
    const auto& images = context.frame.images.textured_billboards;
    draws_.clear();
    for (const auto& run : images.runs) {
        const auto texture = context.renderer.assets.texture_for_packet(run.texture_key);
        if (texture.id() != 0)
            draws_.push_back({run, texture});
    }
    if (draws_.empty())
        return;

    vertices_.reserve(context, images.vertices.size());
    uniforms_.reserve(context, 2);
    framebuffer_ = model_framebuffer(context);
    pipelines_ = {};
    for (const auto& draw : draws_) {
        auto& pipeline = pipelines_[draw.run.additive];
        if (pipeline == nullptr) {
            const auto blend =
                draw.run.additive != 0 ? gfx::blend_factor::one : gfx::blend_factor::inverse_source_alpha;
            pipeline = &transparent_model_pipeline(
                context, programs, {.streams = billboard_streams, .attributes = billboard_attributes}, blend);
        }
    }
}

void textured_billboard_pass::bind_shared_rows(pass_context& context) {
    if (draws_.empty())
        return;
    using binding = gfx::resource_binding;
    const auto& rigid = context.renderer.rigid;
    const auto atmosphere = rigid.atmosphere();
    const auto sampler = rigid.linear_sampler();
    for (auto& draw : draws_) {
        const std::array bindings{binding{uniforms_.buffer().id(), 0, uniform_payload},
                                  binding{draw.texture.id()},
                                  binding{sampler.id()},
                                  binding{atmosphere.uniform.id(), 0, sizeof(atmosphere_uniform)},
                                  binding{atmosphere.sky_view.id()},
                                  binding{atmosphere.sampler.id()}};
        draw.set = context.targets.passes().resource_set(programs.plain, pipelines_[draw.run.additive]->layout(0),
                                                         bindings, draw.run.texture_key);

        const auto known = cached_textures_.find(draw.run.texture_key);
        if (known == cached_textures_.end() || known->second.id() != draw.texture.id())
            new_textures_.try_emplace(draw.run.texture_key, draw.texture);
    }
}

void textured_billboard_pass::record(record_context& context) {
    if (draws_.empty())
        return;
    const auto& images = context.frame.images;
    const bool fog = images.environment.has_atmosphere;
    std::array<textured_fog_slot, 2> uniform{};
    std::ranges::copy(std::span{images.model}.first<16>(), uniform.front().matrix.begin());
    uniform.front().lanes[1] = fog ? 1.0F : 0.0F;
    uniform.back() = uniform.front();
    uniform.back().lanes[0] = 1.0F;
    const auto& commands = context.commands;
    upload(commands, uniforms_.buffer(), std::span{uniform}.first(fog ? 2 : 1));
    upload(commands, vertices_.buffer(), images.textured_billboards.vertices);
    commands.set_framebuffer(framebuffer_);
    commands.set_vertex_buffer(0, vertices_.buffer());

    for (const auto& draw : draws_) {
        const auto offset = fog ? draw.run.additive * static_cast<uint32_t>(sizeof(textured_fog_slot)) : 0U;
        pipelines_[draw.run.additive]->bind(commands, std::array{gfx::graphics_set_binding{0, draw.set, offset}});
        commands.draw(draw.run.vertex_count, 1, draw.run.first_vertex);
        ++context.result.recorded_draw_count;
        ++context.result.scene_draw_count;
    }
    ++context.result.recorded_pass_count;
}

void textured_billboard_pass::publish() noexcept {
    vertices_.publish();
    uniforms_.publish();
    for (const auto key : retired_keys_)
        cached_textures_.erase(key);
    cached_textures_.merge(new_textures_);
}

void textured_billboard_pass::discard() noexcept {
    vertices_.discard();
    uniforms_.discard();
    new_textures_.clear();
}

void textured_billboard_pass::abandon() noexcept {
    vertices_.abandon();
    uniforms_.abandon();
}

} // namespace khaoz::render
