#include "p4_environment_passes.hpp"

#include "p4_output_passes.hpp"
#include "renderer_state.hpp"

#include <array>
#include <span>
#include <stdexcept>

namespace khaoz::render {
namespace {

using enum gfx::texture_usage;
using enum gfx::pixel_format;
constexpr gfx::texture_desc transmittance_desc{256, 64, rgba16_float, render_target | sampled};
constexpr gfx::texture_desc multi_scattering_desc{32, 32, rgba16_float, render_target | sampled};

gfx::resource_binding atmosphere_binding(gfx::buffer_handle uniform) noexcept {
    return {uniform.id(), 0, sizeof(atmosphere_uniform)};
}

std::array<float, 16> physical_inputs(const khaoz_render_atmosphere_settings& s) noexcept {
    return {
        s.planet_radius_km, s.atmosphere_height_km,
        s.ground_albedo,    s.ozone_width,
        s.rayleigh[0],      s.rayleigh[1],
        s.rayleigh[2],      s.rayleigh[3],
        s.mie[0],           s.mie[1],
        s.mie[2],           s.mie[3],
        s.ozone[0],         s.ozone[1],
        s.ozone[2],         s.ozone[3],
    };
}

} // namespace

void atmosphere_pass::lut_draw::prepare(pass_context& context, std::string_view program, gfx::texture_handle texture,
                                        std::span<const gfx::resource_binding> resources) {
    constexpr std::array colors{gfx::color_attachment{.format = rgba16_float}};
    pipeline = &context.pipeline({program, {}}, {.colors = colors, .depth_clip = false});
    framebuffer = context.renderer.gpu.create_framebuffer(std::array{texture});
    bindings = context.renderer.gpu.create_set(pipeline->layout(0), resources);
}

void atmosphere_pass::lut_draw::record(pass_context& context) const {
    context.commands.set_framebuffer(framebuffer.borrow());
    fullscreen(context.commands, *pipeline, bindings.borrow());
    ++context.result.recorded_pass_count;
    ++context.result.recorded_draw_count;
}

void atmosphere_pass::lut_draw::abandon() noexcept {
    bindings.abandon();
    framebuffer.abandon();
}

atmosphere_pass::lut_resources::lut_resources(pass_context& context) {
    const auto gpu = context.renderer.gpu;
    const auto atmosphere = context.renderer.rigid.atmosphere();
    sky_view = atmosphere.sky_view;
    transmittance = gpu.create_texture(transmittance_desc);
    multi_scattering = gpu.create_texture(multi_scattering_desc);
    clamp = gpu.create_sampler({gfx::sampler_filter::linear});
    const auto uniform = atmosphere_binding(atmosphere.uniform);
    const auto trans = gfx::resource_binding{transmittance.borrow().id()};
    const auto multi = gfx::resource_binding{multi_scattering.borrow().id()};
    const auto sampler = gfx::resource_binding{clamp.borrow().id()};
    transmittance_draw.prepare(context, "sky.transmittance", transmittance.borrow(), std::array{uniform});
    multi_scattering_draw.prepare(context, "sky.multi-scattering", multi_scattering.borrow(),
                                  std::array{uniform, trans, sampler});
    sky_view_draw.prepare(context, "sky.sky-view", sky_view, std::array{uniform, trans, multi, sampler});
}

pass_access atmosphere_pass::access(const pass_context& context) const {
    if (context.frame.images.environment.has_atmosphere)
        return {.writes = atmosphere_sky_view_target};
    return {};
}

void atmosphere_pass::prepare(pass_context& context) {
    next_enabled_ = context.frame.images.environment.has_atmosphere;
    if (next_enabled_ && !resources_)
        resources_.emplace(context);
}

void atmosphere_pass::record(record_context& context) {
    next_counts_ = counts_;
    if (next_enabled_ || enabled_) {
        const auto& uniform = context.frame.images.environment.atmosphere;
        context.commands.update_buffer(context.renderer.rigid.atmosphere().uniform, 0,
                                       std::as_bytes(std::span{&uniform, 1}));
    }
    if (next_enabled_) {
        if (!resources_)
            throw std::logic_error("The atmosphere LUTs were not prepared");
        auto& resources = *resources_;
        next_physical_ = physical_inputs(context.frame.environment.atmosphere);
        if (physical_ != next_physical_) {
            // The host can submit a refused list, so the tables are unknown until this record publishes.
            physical_.reset();
            resources.transmittance_draw.record(context);
            resources.multi_scattering_draw.record(context);
            ++next_counts_.static_builds;
        }
        resources.sky_view_draw.record(context);
        ++next_counts_.sky_view_draws;
    }
    context.diagnostics.atmosphere_counts = next_counts_;
}

void atmosphere_pass::publish() noexcept {
    enabled_ = next_enabled_;
    if (enabled_)
        physical_ = next_physical_;
    counts_ = next_counts_;
}

void atmosphere_pass::abandon() noexcept {
    if (!resources_)
        return;
    resources_->sky_view_draw.abandon();
    resources_->multi_scattering_draw.abandon();
    resources_->transmittance_draw.abandon();
    resources_->clamp.abandon();
    resources_->multi_scattering.abandon();
    resources_->transmittance.abandon();
}

std::optional<recorded_lut> atmosphere_pass::lookup_lut(uint32_t kind) const noexcept {
    if (kind < KHAOZ_RENDER_DIAGNOSTIC_ATMOSPHERE_TRANSMITTANCE || kind > KHAOZ_RENDER_DIAGNOSTIC_ATMOSPHERE_SKY_VIEW)
        return std::nullopt;
    if (!enabled_ || !resources_)
        return recorded_lut{};
    if (kind == KHAOZ_RENDER_DIAGNOSTIC_ATMOSPHERE_TRANSMITTANCE)
        return recorded_lut{resources_->transmittance.borrow(), transmittance_desc};
    if (kind == KHAOZ_RENDER_DIAGNOSTIC_ATMOSPHERE_MULTIPLE_SCATTERING)
        return recorded_lut{resources_->multi_scattering.borrow(), multi_scattering_desc};
    return recorded_lut{resources_->sky_view, rigid_atmosphere_resources::sky_view_desc};
}

pass_access sky_background_pass::access(const pass_context& context) const {
    using enum frame_target;
    constexpr static std::array ordinary_reads{recording_target{color}, recording_target{depth}};
    constexpr static std::array physical_reads{ordinary_reads[0], ordinary_reads[1], atmosphere_sky_view_target[0]};
    constexpr static std::array msaa_reads{ms_scene_color, ordinary_reads[1]};
    constexpr static std::array msaa_physical_reads{msaa_reads[0], msaa_reads[1], atmosphere_sky_view_target[0]};
    const bool msaa = context.targets.layout().key().output.samples > 1;
    const std::span<const recording_target> raster_reads = msaa ? msaa_reads : ordinary_reads;
    const std::span<const recording_target> reads =
        context.frame.images.environment.has_atmosphere
            ? std::span<const recording_target>{msaa ? msaa_physical_reads : physical_reads}
            : raster_reads;
    return {.reads = reads,
            .writes = raster_reads.first<1>(),
            .active = context.frame.images.environment.has_sky && draws_background(stage_, context)};
}

void sky_background_pass::prepare(pass_context& context) {
    using enum frame_target;
    auto& targets = context.targets;
    const auto& layout = targets.layout();
    const frame_outputs output{layout, std::array{color}, true};
    auto desc = post_pipeline(output);
    desc.depth =
        gfx::depth_attachment{.format = layout.describe(depth).format, .test = true, .comparison = gfx::compare::equal};
    pipeline_ = &context.pipeline({"sky.background", {}}, desc);
    uniform_.ensure(context.renderer.gpu);
    const auto atmosphere = context.renderer.rigid.atmosphere();
    framebuffer_ = targets.framebuffer(std::array{targets.attachment(color)}, targets.attachment(depth));
    const std::string_view set_name =
        stage_ == background_stage::ordinary ? "sky.background" : "sky.background.before-copy";
    bindings_ = targets.resource_set(set_name, pipeline_->layout(0),
                                     std::array{uniform_.binding(), atmosphere_binding(atmosphere.uniform),
                                                gfx::resource_binding{atmosphere.sky_view.id()},
                                                gfx::resource_binding{atmosphere.sampler.id()}});
}

void sky_background_pass::record(record_context& context) {
    const auto& uniform = context.frame.images.environment.sky;
    context.commands.update_buffer(uniform_.buffer(), 0, std::as_bytes(std::span{&uniform, 1}));
    context.commands.set_framebuffer(framebuffer_);
    fullscreen(context.commands, *pipeline_, bindings_);
    ++context.result.recorded_pass_count;
    ++context.result.recorded_draw_count;
    ++context.result.scene_draw_count;
}

} // namespace khaoz::render
