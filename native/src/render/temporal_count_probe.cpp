#include "temporal_count_probe.hpp"

#include "gfx/readback.hpp"
#include "renderer_state.hpp"

namespace khaoz::render {
namespace {

constexpr gfx::texture_desc grid{32, 18, gfx::pixel_format::rgba8_unorm,
                                 gfx::texture_usage::render_target | gfx::texture_usage::sampled};
constexpr gfx::texture_desc staged_grid{grid.width, grid.height, grid.format, gfx::texture_usage::staging};

// Inverts the k / 16 a cell stores in eight bits, exactly for every k from 0 to 16.
constexpr uint32_t samples(uint8_t stored) noexcept { return (uint32_t{stored} * 16 + 127) / 255; }

} // namespace

pass_access temporal_count_probe::access(const pass_context& context) const {
    static constexpr std::array reads{resolved_history};
    return {.reads = reads, .active = counts_resolve(context.frame)};
}

void temporal_count_probe::prepare(pass_context& context) {
    if (target_.borrow().id() == 0) {
        const auto gpu = context.renderer.gpu;
        grid_ = gpu.create_texture(grid);
        staging_ = gpu.create_texture(staged_grid);
        target_ = gpu.create_framebuffer(std::array{grid_.borrow()});
    }
    const auto colors = color_attachments(std::array{grid.format});
    draw_ = resolve_.replay(context, count_programs, fullscreen_pipeline(colors), 1);
    draw_.target = target_.borrow();
}

void temporal_count_probe::record(pass_context& context) {
    draw_.record(context);
    context.commands.copy_texture(grid_.borrow(), staging_.borrow());
    ++context.result.recorded_pass_count;
    recorded_ = context.temporal->frame_index;
}

khaoz_render_temporal_counts temporal_count_grid::read(gfx::device gpu) const {
    khaoz_render_temporal_counts counts{};
    counts.frame_index = frame_index;
    const auto texels = gfx::read_staged_rgba8(gpu, staged, staged_grid);
    for (std::size_t texel = 0; texel < texels.size(); texel += 4) {
        counts.disoccluded_samples += samples(texels[texel]);
        counts.reactive_samples += samples(texels[texel + 1]);
        counts.clipped_samples += samples(texels[texel + 2]);
    }
    return counts;
}

std::optional<temporal_count_grid> temporal_count_probe::armed() const noexcept {
    if (!armed_)
        return std::nullopt;
    return temporal_count_grid{staging_.borrow(), *armed_};
}

void temporal_count_probe::abandon() noexcept {
    target_.abandon();
    grid_.abandon();
    staging_.abandon();
}

} // namespace khaoz::render
