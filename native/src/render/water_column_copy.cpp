#include "water_column_copy.hpp"

#include "p4_output_passes.hpp"

namespace khaoz::render {
namespace {

constexpr std::array scene_color{recording_target{frame_target::color}};
constexpr std::array ms_color{ms_scene_color};
constexpr std::array copied_color{water_column_color};
constexpr auto copy_image = std::get<std::string_view>(water_column_color);

bool wanted(const pass_context& context) noexcept { return context.frame.images.water.column_planes != 0; }

bool resolves(const pass_context& context) noexcept { return context.targets.layout().key().output.samples > 1; }

} // namespace

gfx::texture_handle copied_scene_color(const pass_context& context) {
    return resolves(context) ? context.targets.texture(frame_target::color) : context.targets.texture(copy_image);
}

pass_access water_column_copy::access(const pass_context& context) const {
    if (!wanted(context))
        return {};
    return {resolves(context) ? std::span{ms_color} : std::span{scene_color}, copied_color};
}

void water_column_copy::prepare(pass_context& context) {
    auto& targets = context.targets;
    if (!wanted(context)) {
        targets.release_pass_texture(copy_image);
        return;
    }
    if (resolves(context))
        return;
    const auto& key = targets.layout().key();
    (void)targets.pass_texture(copy_image, {.width = key.width,
                                            .height = key.height,
                                            .format = key.output.color,
                                            .usage = gfx::texture_usage::sampled});
}

void water_column_copy::record(pass_context& context) {
    if (!wanted(context))
        return;
    const auto& targets = context.targets;
    const auto source = targets.attachment(frame_target::color);
    const auto copy = copied_scene_color(context);
    const bool resolve = resolves(context);
    if (resolve) {
        // The water loads every sample again.
        context.commands.resolve_texture(source, copy, gfx::resolve_source_store::preserve);
    } else {
        const auto& key = targets.layout().key();
        const gfx::texture_copy base_level{key.width, key.height};
        context.commands.copy_texture(source, copy, &base_level);
    }
    const auto path = resolve ? KHAOZ_RENDER_WATER_COLUMN_MSAA_RESOLVE : KHAOZ_RENDER_WATER_COLUMN_SINGLE_SAMPLE_COPY;
    const khaoz_render_water_column column{context.frame.images.water.column_planes, static_cast<uint32_t>(path)};
    context.diagnostics.publish(KHAOZ_RENDER_DIAGNOSTIC_WATER_COLUMN, std::as_bytes(std::span{&column, 1}));
    ++context.result.recorded_pass_count;
}

} // namespace khaoz::render
