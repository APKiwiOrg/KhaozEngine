#include "outline_masks.hpp"

#include <array>
#include <string>

namespace khaoz::render {
namespace {

using enum gfx::texture_usage;

outline_mask_image ensure_image(frame_targets& targets, std::string_view name, gfx::pixel_format format,
                                uint32_t levels) {
    const auto depth = targets.layout().describe(frame_target::depth);
    constexpr auto single_level = render_target | sampled;
    outline_mask_image image;
    image.description = {.width = depth.width,
                         .height = depth.height,
                         .format = format,
                         .usage = levels > 1 ? single_level | generate_mipmaps : single_level,
                         .mip_levels = levels};
    image.sampled = image.raster = targets.pass_texture(name, image.description);
    if (depth.sample_count > 1)
        image.raster = targets.pass_texture(std::string{name} + ".msaa", {.width = depth.width,
                                                                          .height = depth.height,
                                                                          .format = format,
                                                                          .usage = render_target,
                                                                          .sample_count = depth.sample_count});
    return image;
}

} // namespace

void outline_mask_image::finish(const gfx::recorder& commands) const {
    if (raster.id() != sampled.id())
        commands.resolve_texture(raster, sampled, gfx::resolve_source_store::discard);
    if (description.mip_levels > 1)
        commands.generate_mipmaps(sampled);
}

outline_masks outline_masks::ensure(frame_targets& targets) {
    const auto& layout = targets.layout();
    const auto levels = layout.describe_resolved(frame_target::color).mip_levels;
    outline_masks masks;
    masks.coverage = ensure_image(targets, "outline.coverage", outline_coverage_format, levels);
    masks.visible = ensure_image(targets, "outline.visible", outline_visible_format, levels);
    masks.visible_depth = ensure_image(targets, "outline.visible-depth", outline_depth_format, 1);
    const auto own_depth = targets.pass_texture("outline.depth", layout.describe(frame_target::depth));
    masks.full = targets.framebuffer(std::array{masks.coverage.raster}, own_depth);
    masks.visible_only = targets.framebuffer(std::array{masks.visible.raster, masks.visible_depth.raster},
                                             targets.attachment(frame_target::depth));
    return masks;
}

} // namespace khaoz::render
