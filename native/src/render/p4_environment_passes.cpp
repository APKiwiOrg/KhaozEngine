#include "p4_environment_passes.hpp"

#include "abi/abi_guard.hpp"
#include "gfx/error.hpp"
#include "gfx/readback.hpp"
#include "p4_output_passes.hpp"
#include "renderer_state.hpp"

#include <array>
#include <cstring>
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

void atmosphere_pass::record(pass_context& context) {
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

bool atmosphere_pass::is_lut_diagnostic(uint32_t kind) noexcept {
    return kind == KHAOZ_RENDER_DIAGNOSTIC_ATMOSPHERE_TRANSMITTANCE ||
           kind == KHAOZ_RENDER_DIAGNOSTIC_ATMOSPHERE_MULTIPLE_SCATTERING ||
           kind == KHAOZ_RENDER_DIAGNOSTIC_ATMOSPHERE_SKY_VIEW;
}

khaoz_status atmosphere_pass::copy_lut(gfx::device gpu, recorded_diagnostics_copy output,
                                       khaoz_render_refusal& refusal) const {
    refusal.descriptor_value = output.kind;
    if (!physical_ || !resources_)
        return KHAOZ_OK;

    auto desc = rigid_atmosphere_resources::sky_view_desc;
    auto texture = resources_->sky_view;
    if (output.kind == KHAOZ_RENDER_DIAGNOSTIC_ATMOSPHERE_TRANSMITTANCE) {
        desc = transmittance_desc;
        texture = resources_->transmittance.borrow();
    } else if (output.kind == KHAOZ_RENDER_DIAGNOSTIC_ATMOSPHERE_MULTIPLE_SCATTERING) {
        desc = multi_scattering_desc;
        texture = resources_->multi_scattering.borrow();
    }
    output.size = desc.width * desc.height * 8U;
    if (output.destination == nullptr && output.capacity == 0)
        return KHAOZ_OK;
    if (output.destination == nullptr || output.capacity < output.size) {
        refusal.reason = KHAOZ_RENDER_REASON_RECORDED_DIAGNOSTICS_CAPACITY;
        refusal.expected = output.size;
        refusal.actual = output.destination == nullptr ? 0 : output.capacity;
        abi::set_last_error("The atmosphere LUT destination is too small");
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
    }
    try {
        const auto pixels = gfx::read_rgba(gpu, texture, desc);
        std::memcpy(output.destination, pixels.data(), pixels.size());
        return KHAOZ_OK;
    } catch (const gfx::error& failure) {
        refusal.reason = KHAOZ_RENDER_REASON_RECORD_GPU_FAILURE;
        refusal.descriptor_value = failure.refusal.reason;
        abi::set_last_error("The GPU refused atmosphere LUT readback");
        return failure.status;
    }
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
    return {.reads = reads, .writes = raster_reads.first<1>(), .active = context.frame.images.environment.has_sky};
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
    bindings_ = targets.resource_set("sky.background", pipeline_->layout(0),
                                     std::array{uniform_.binding(), atmosphere_binding(atmosphere.uniform),
                                                gfx::resource_binding{atmosphere.sky_view.id()},
                                                gfx::resource_binding{atmosphere.sampler.id()}});
}

void sky_background_pass::record(pass_context& context) {
    const auto& uniform = context.frame.images.environment.sky;
    context.commands.update_buffer(uniform_.buffer(), 0, std::as_bytes(std::span{&uniform, 1}));
    context.commands.set_framebuffer(framebuffer_);
    fullscreen(context.commands, *pipeline_, bindings_);
    ++context.result.recorded_pass_count;
    ++context.result.recorded_draw_count;
    ++context.result.scene_draw_count;
}

} // namespace khaoz::render
