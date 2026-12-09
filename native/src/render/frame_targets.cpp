#include "frame_targets.hpp"

#include "frame_pipelines.hpp"

namespace khaoz::render {

frame_targets::frame_targets(gfx::device gpu, uint32_t width, uint32_t height, const frame_target_bindings& bindings)
    : width_(width), height_(height) {
    constexpr auto sampled_target = gfx::texture_usage::sampled | gfx::texture_usage::render_target;
    const auto color_desc = gfx::texture_desc{width, height, frame_color_format, sampled_target};
    color_ = gpu.create_texture(color_desc);
    normal_ = gpu.create_texture({width, height, frame_normal_format, sampled_target});
    depth_color_ = gpu.create_texture({width, height, frame_depth_color_format, sampled_target});
    depth_ = gpu.create_texture({width, height, frame_depth_format, gfx::texture_usage::depth_stencil});
    for (auto& image : ping_)
        image = gpu.create_texture(color_desc);

    const std::array opaque_colors{color_.borrow(), normal_.borrow(), depth_color_.borrow()};
    opaque_ = gpu.create_framebuffer(opaque_colors, depth_.borrow());
    color_depth_ = gpu.create_framebuffer(std::array{color_.borrow()}, depth_.borrow());
    ping_a_ = gpu.create_framebuffer(std::array{ping_[0].borrow()});
    ping_b_ = gpu.create_framebuffer(std::array{ping_[1].borrow()});

    using binding = gfx::resource_binding;
    const auto linear = binding{bindings.linear.id()};
    const auto point = binding{bindings.point.id()};
    tone_ = gpu.create_set(bindings.tone, std::array{binding{color_.borrow().id()}, linear, bindings.tone_uniform});
    const auto ping_a = binding{ping_[0].borrow().id()};
    edge_ =
        gpu.create_set(bindings.edge, std::array{ping_a, binding{normal_.borrow().id()},
                                                 binding{depth_color_.borrow().id()}, point, bindings.edge_uniform});
    const std::array samplers{linear, point};
    for (size_t source = 0; source < ping_.size(); ++source) {
        for (size_t filter = 0; filter < samplers.size(); ++filter) {
            blit_[source][filter] = gpu.create_set(bindings.blit, std::array{binding{ping_[source].borrow().id()},
                                                                             samplers[filter], bindings.blit_uniform});
        }
    }
}

bool frame_targets::matches(uint32_t width, uint32_t height) const noexcept {
    return width_ == width && height_ == height;
}

void frame_targets::abandon() noexcept {
    for (auto& source : blit_)
        for (auto& set : source)
            set.abandon();
    tone_.abandon();
    edge_.abandon();
    opaque_.abandon();
    color_depth_.abandon();
    ping_a_.abandon();
    ping_b_.abandon();
    for (auto& image : ping_)
        image.abandon();
    color_.abandon();
    normal_.abandon();
    depth_color_.abandon();
    depth_.abandon();
}

} // namespace khaoz::render
