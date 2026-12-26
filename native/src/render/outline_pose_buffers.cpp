#include "outline_pose_buffers.hpp"

namespace khaoz::render {

void outline_pose_buffers::prepare(pass_context& context, const frame_pipeline* posed) {
    const auto& poses = context.frame.images.outlines.poses;
    palettes_.reserve(context, poses.palettes.size());
    vertices_.reserve(context, poses.vertices.size());
    if (posed != nullptr)
        palette_set_ = context.targets.resource_set(
            "outline.palette", posed->layout(2),
            std::array{gfx::resource_binding{palettes_.buffer().id(), 0, skin_palette_bytes}});
}

void outline_pose_buffers::record(const pass_context& context) const {
    const auto& poses = context.frame.images.outlines.poses;
    if (!poses.palettes.empty())
        upload(context.commands, palettes_.buffer(), poses.palettes);
    if (!poses.vertices.empty())
        upload(context.commands, vertices_.buffer(), poses.vertices);
}

void outline_pose_buffers::publish() noexcept {
    palettes_.publish();
    vertices_.publish();
}

void outline_pose_buffers::discard() noexcept {
    palettes_.discard();
    vertices_.discard();
}

void outline_pose_buffers::abandon() noexcept {
    palettes_.abandon();
    vertices_.abandon();
}

} // namespace khaoz::render
