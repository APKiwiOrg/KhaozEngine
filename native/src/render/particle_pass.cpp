#include "particle_pass.hpp"

#include "p1_recording_passes.hpp"
#include "p4_environment_passes.hpp"
#include "p4_output_passes.hpp"
#include "renderer_state.hpp"

#include <algorithm>
#include <array>
#include <charconv>
#include <cstddef>
#include <cstdint>
#include <span>
#include <string_view>

namespace khaoz::render {
namespace {

using binding = gfx::resource_binding;
using enum frame_target;

constexpr std::string_view program = "effects.particle";
constexpr std::string_view set_prefix = "particle/";
constexpr std::string_view neutral_atlas = "particle.neutral-atlas";
constexpr std::string_view neutral_motion = "particle.neutral-motion";
constexpr std::array particle_targets{recording_target{color}, recording_target{depth}, recording_target{depth_color},
                                      atmosphere_sky_view_target[0]};
constexpr std::array ms_particle_targets{ms_scene_color, particle_targets[1], particle_targets[2], particle_targets[3]};
constexpr std::array streams{gfx::vertex_stream{sizeof(particle_images::instance), 1}};
constexpr std::array attributes{
    gfx::vertex_attribute{0, 0, gfx::vertex_format::float4},  gfx::vertex_attribute{0, 16, gfx::vertex_format::float4},
    gfx::vertex_attribute{0, 32, gfx::vertex_format::float4}, gfx::vertex_attribute{0, 48, gfx::vertex_format::float4},
    gfx::vertex_attribute{0, 64, gfx::vertex_format::float4}, gfx::vertex_attribute{0, 80, gfx::vertex_format::float4}};

struct particle_set_name {
    particle_set_name(uint32_t atlas_key, uint32_t motion_key) noexcept {
        auto* end = text.data() + text.size();
        const auto start = std::ranges::copy(set_prefix, text.data()).out;
        auto atlas = std::to_chars(start, end, atlas_key);
        *atlas.ptr++ = '/';
        const auto motion = std::to_chars(atlas.ptr, end, motion_key);
        length = static_cast<std::size_t>(motion.ptr - text.data());
    }

    [[nodiscard]] std::string_view view() const noexcept { return {text.data(), length}; }

  private:
    // Two ten-digit keys and their separator.
    std::array<char, set_prefix.size() + 21> text{};
    std::size_t length{};
};

gfx::texture_handle ensure_texel(pass_context& context, std::string_view name, std::array<uint8_t, 4> rgba) {
    auto& passes = context.targets.passes();
    if (passes.holds(name))
        return passes.image(name);
    const auto texel = passes.ensure_image(name, {1, 1, gfx::pixel_format::rgba8_unorm, gfx::texture_usage::sampled});
    context.renderer.gpu.upload_texture(texel, {1, 1}, std::as_bytes(std::span{rgba}));
    return texel;
}

} // namespace

pass_access particle_pass::access(const pass_context& context) const {
    if (context.frame.images.particles.instances.empty())
        return {.active = !cached_textures_.empty()};
    const std::span targets =
        context.targets.layout().key().output.samples > 1 ? ms_particle_targets : particle_targets;
    return {targets.first(context.frame.images.environment.has_atmosphere ? targets.size() : targets.size() - 1),
            targets.first(1)};
}

void particle_pass::remove_unpublished(pass_context& context) {
    retired_keys_.clear();
    retired_images_.clear();
    for (const auto& [key, image] : cached_textures_) {
        if (context.renderer.assets.texture_for_packet(key).id() == image.id())
            continue;
        retired_keys_.push_back(key);
        retired_images_.push_back(image.id());
    }
    if (!retired_images_.empty())
        context.targets.passes().release_sets_naming(retired_images_);
}

gfx::texture_handle particle_pass::texture_for(pass_context& context, uint32_t key) {
    const auto texture = context.renderer.assets.texture_for_packet(key);
    if (texture.id() != 0) {
        const auto known = cached_textures_.find(key);
        if (known == cached_textures_.end() || known->second.id() != texture.id())
            new_textures_.try_emplace(key, texture);
    }
    return texture;
}

void particle_pass::prepare(pass_context& context) {
    remove_unpublished(context);
    if (context.frame.images.particles.instances.empty())
        return;
    auto& targets = context.targets;
    const auto& layout = targets.layout();
    frame_outputs outputs{layout, std::array{color}, true};
    auto& surface = outputs.colors.front();
    surface.blend = true;
    surface.source_color = surface.source_alpha = gfx::blend_factor::one;
    surface.destination_color = surface.destination_alpha = gfx::blend_factor::inverse_source_alpha;
    outputs.depth = gfx::depth_attachment{
        .format = layout.describe(depth).format, .test = true, .comparison = gfx::compare::less_equal};
    gfx::pipeline_desc desc{.streams = streams, .attributes = attributes, .depth_clip = false};
    outputs.apply(desc);
    pipeline_ = &context.pipeline({program, {}}, desc);
    framebuffer_ = targets.framebuffer(std::array{targets.attachment(color)}, targets.attachment(depth));
    instances_.reserve(context, context.frame.images.particles.instances.size());
    uniform_.reserve(context, 1);
}

void particle_pass::bind_shared_rows(pass_context& context) {
    const auto& runs = context.frame.images.particles.runs;
    sets_.clear();
    if (runs.empty())
        return;
    sets_.reserve(runs.size());
    const auto& rigid = context.renderer.rigid;
    const auto atmosphere = rigid.atmosphere();
    auto& passes = context.targets.passes();
    for (const auto& run : runs) {
        auto atlas = texture_for(context, run.atlas_key);
        auto motion = texture_for(context, run.motion_key);
        // Every key without a texture shares one set, because nothing would release a set named after it.
        const particle_set_name pair{atlas.id() != 0 ? run.atlas_key : 0, motion.id() != 0 ? run.motion_key : 0};
        if (atlas.id() == 0)
            atlas = ensure_texel(context, neutral_atlas, {255, 255, 255, 255});
        if (motion.id() == 0)
            motion = ensure_texel(context, neutral_motion, {128, 128, 0, 255});
        const std::array bindings{binding{uniform_.buffer().id(), 0, sizeof(particle_images::frame)},
                                  binding{context.targets.texture(depth_color).id()},
                                  binding{rigid.point_sampler().id()},
                                  binding{motion.id()},
                                  binding{atlas.id()},
                                  binding{rigid.linear_sampler().id()},
                                  binding{atmosphere.uniform.id(), 0, sizeof(atmosphere_uniform)},
                                  binding{atmosphere.sky_view.id()},
                                  binding{atmosphere.sampler.id()}};
        sets_.push_back(passes.resource_set(pair.view(), pipeline_->layout(0), bindings));
    }
}

void particle_pass::record(record_context& context) {
    const auto& particles = context.frame.images.particles;
    if (particles.runs.empty())
        return;
    const auto& commands = context.commands;
    upload(commands, instances_.buffer(), particles.instances);
    upload(commands, uniform_.buffer(), particles.frame);
    commands.set_framebuffer(framebuffer_);
    commands.set_vertex_buffer(0, instances_.buffer());
    for (std::size_t i = 0; i < particles.runs.size(); ++i) {
        const auto& run = particles.runs[i];
        bind(commands, *pipeline_, sets_[i]);
        commands.draw(6, run.instance_count, 0, run.first_instance);
    }
    ++context.result.recorded_pass_count;
    const auto draws = static_cast<uint32_t>(particles.runs.size());
    context.result.recorded_draw_count += draws;
    context.result.scene_draw_count += draws;
}

void particle_pass::publish() noexcept {
    instances_.publish();
    uniform_.publish();
    for (const auto key : retired_keys_)
        cached_textures_.erase(key);
    cached_textures_.merge(new_textures_);
}

void particle_pass::discard() noexcept {
    instances_.discard();
    uniform_.discard();
    new_textures_.clear();
}

void particle_pass::abandon() noexcept {
    instances_.abandon();
    uniform_.abandon();
}

} // namespace khaoz::render
