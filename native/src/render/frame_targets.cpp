#include "frame_targets.hpp"

namespace khaoz::render {

frame_targets::frame_targets(gfx::device gpu, frame_target_key key, uint64_t generation,
                             const frame_target_bindings& bindings)
    : layout_(key), generation_(generation) {
    using enum frame_target;
    std::array<gfx::texture_handle, frame_target_layout::max_color_count> opaque_colors{};
    size_t color_count = 0;
    for (const auto kind : layout_.opaque_colors()) {
        auto& image = images_.at(index(kind));
        auto desc = layout_.describe(kind);
        image = gpu.create_texture(desc);
        opaque_colors.at(color_count++) = image.borrow();
        if (desc.sample_count > 1) {
            desc.sample_count = 1;
            resolved_.at(index(kind)) = gpu.create_texture(desc);
        }
    }
    for (const auto kind : {depth, ping_a, ping_b})
        images_.at(index(kind)) = gpu.create_texture(layout_.describe(kind));

    opaque_ = gpu.create_framebuffer(std::span{opaque_colors}.first(color_count), attachment(depth));
    color_depth_ = gpu.create_framebuffer(std::array{attachment(color)}, attachment(depth));
    const std::array pings{texture(ping_a), texture(ping_b)};
    ping_a_ = gpu.create_framebuffer(std::span{pings}.first<1>());
    ping_b_ = gpu.create_framebuffer(std::span{pings}.last<1>());

    using binding = gfx::resource_binding;
    const auto linear = binding{bindings.linear.id()};
    const auto point = binding{bindings.point.id()};
    tone_ = gpu.create_set(bindings.tone, std::array{binding{texture(color).id()}, linear, bindings.tone_uniform});
    edge_ = gpu.create_set(bindings.edge, std::array{binding{pings.front().id()}, binding{texture(normal).id()},
                                                     binding{texture(depth_color).id()}, point, bindings.edge_uniform});
    const std::array samplers{linear, point};
    for (size_t source = 0; source < pings.size(); ++source) {
        for (size_t filter = 0; filter < samplers.size(); ++filter) {
            blit_[source][filter] = gpu.create_set(
                bindings.blit, std::array{binding{pings[source].id()}, samplers[filter], bindings.blit_uniform});
        }
    }
}

gfx::texture_handle frame_targets::texture(frame_target kind) const {
    const auto resolved = resolved_.at(index(kind)).borrow();
    return resolved.id() != 0 ? resolved : attachment(kind);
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
    for (auto& image : resolved_)
        image.abandon();
    for (auto& image : images_)
        image.abandon();
}

const frame_targets& frame_target_cache::ensure(gfx::device gpu, frame_target_key key,
                                                const frame_target_bindings& bindings) {
    if (!active_ || active_->layout().key() != key) {
        const auto generation = active_ ? active_->generation() + 1 : 1;
        // GPU command recordings retain captured targets and sets through submission completion.
        active_ = std::make_unique<frame_targets>(gpu, key, generation, bindings);
    }
    return *active_;
}

void frame_target_cache::abandon() noexcept {
    if (active_)
        active_->abandon();
}

} // namespace khaoz::render
