#include "transparent_model_pipeline.hpp"

#include "p1_recording_passes.hpp"
#include "p4_output_passes.hpp"

#include <algorithm>
#include <array>

namespace khaoz::render {

const frame_pipeline& transparent_model_pipeline(pass_context& context, const model_programs& programs,
                                                 gfx::pipeline_desc description, gfx::blend_factor destination) {
    const auto& layout = context.targets.layout();
    const auto& output = layout.key().output;
    frame_outputs outputs{layout, layout.opaque_colors(), true};
    for (auto& kept : std::span{outputs.colors}.first(outputs.count)) {
        kept.blend = true;
        kept.source_color = kept.source_alpha = gfx::blend_factor::zero;
        kept.destination_color = kept.destination_alpha = gfx::blend_factor::one;
    }
    auto& color = outputs.colors.front();
    color.source_color = color.source_alpha = gfx::blend_factor::source_alpha;
    color.destination_color = color.destination_alpha = destination;
    outputs.apply(description);
    enable_depth(description, gfx::compare::less_equal, false);
    const auto program = output.motion ? programs.motion : programs.plain;
    return context.pipeline({program, output.model_variant(), programs.dynamic}, description);
}

gfx::framebuffer_handle model_framebuffer(pass_context& context) {
    auto& targets = context.targets;
    const auto kinds = targets.layout().opaque_colors();
    std::array<gfx::texture_handle, frame_target_layout::max_color_count> colors{};
    std::ranges::transform(kinds, colors.begin(), [&](auto kind) { return targets.attachment(kind); });
    return targets.framebuffer(std::span{colors}.first(kinds.size()), targets.attachment(frame_target::depth));
}

pass_access transparent_model_access(const pass_context& context, bool active) {
    static constexpr std::array single{recording_target{frame_target::color}, recording_target{frame_target::depth}};
    static constexpr std::array multisampled{ms_scene_color, recording_target{frame_target::depth}};
    const std::span used = context.targets.layout().key().output.samples > 1 ? multisampled : single;
    return {.reads = used, .writes = used.first(1), .active = active};
}

} // namespace khaoz::render
