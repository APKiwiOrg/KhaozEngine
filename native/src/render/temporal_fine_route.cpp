#include "temporal_fine_route.hpp"

#include "temporal_history.hpp"
#include "temporal_resolve_passes.hpp"

#include <algorithm>

namespace khaoz::render {
namespace {

using binding = gfx::resource_binding;
using enum gfx::pixel_format;

constexpr std::string_view classify_program = "temporal.detail-classify";
constexpr std::string_view classify_store_program = "temporal.detail-classify-store";
constexpr std::string_view resolve_program = "temporal.detail-resolve";
constexpr std::string_view store_program = "temporal.depth-visibility-store";
constexpr std::string_view update_program = "temporal.detail-update";
constexpr std::string_view classification_image = "temporal.fine.classification";
constexpr std::array pair_images{std::string_view{"temporal.fine.0"}, std::string_view{"temporal.fine.1"}};
constexpr std::array child_images{std::string_view{"temporal.fine.child.0"}, std::string_view{"temporal.fine.child.1"},
                                  std::string_view{"temporal.fine.child.2"}, std::string_view{"temporal.fine.child.3"}};

} // namespace

void temporal_fine_route::create(pass_context& context, const scene_inputs& scene) {
    using enum gfx::texture_usage;
    auto& history = *context.history;
    auto& detail = history.detail();
    const auto& extent = history.extent();
    // The classification is display sized and both stores internal sized, so only equal grids share its pass.
    const bool stores = extent.width == extent.internal_width && extent.height == extent.internal_height;

    const gfx::texture_desc child{extent.width, extent.height, rgba16_float, render_target | sampled};
    std::array<gfx::texture_handle, pair_images.size()> pair{};
    for (std::size_t i = 0; i < pair.size(); ++i)
        pair[i] = detail.ensure_image(pair_images[i], {child.width * 2, child.height * 2, child.format, child.usage});
    const auto classification =
        detail.ensure_image(classification_image, {child.width, child.height, r8_unorm, child.usage});
    std::array<gfx::texture_handle, child_images.size()> children{};
    for (std::size_t i = 0; i < children.size(); ++i)
        children[i] = detail.ensure_image(child_images[i], child);

    const auto classified = color_attachments(std::array{r8_unorm, r32_float, r8_unorm});
    const auto resolved = color_attachments(
        std::array{rgba16_float, rgba16_float, rgba16_float, rgba16_float, rgba16_float, rgba16_float});
    const auto& classifies = context.pipeline({stores ? classify_store_program : classify_program, {}},
                                              fullscreen_pipeline(std::span{classified}.first(stores ? 3 : 1)));
    const auto& resolves = context.pipeline({resolve_program, {}}, fullscreen_pipeline(resolved));
    const auto& updates = context.pipeline({update_program, {}}, fullscreen_pipeline(std::span{resolved}.first<1>()));
    const auto child_set =
        detail.resource_set(update_program, updates.layout(0),
                            std::array{binding{children[0].id()}, binding{children[1].id()}, binding{children[2].id()},
                                       binding{children[3].id()}, scene.clamp});
    temporal_draw stored;
    if (!stores) {
        stored.pipeline = &context.pipeline({store_program, {}}, fullscreen_pipeline(std::span{classified}.last<2>()));
        stored.sets[0] =
            detail.resource_set(store_program, stored.pipeline->layout(0),
                                std::array{binding{scene.depth.id()}, binding{scene.motion.id()}, scene.clamp,
                                           scene.depth_store, binding{scene.visibility.id()}});
    }

    for (uint32_t write = 0; write < pair.size(); ++write) {
        const auto& slot = history.slot(write);
        const auto depth = slot.depth.borrow();
        const auto visibility = slot.visibility.borrow();
        const std::array read{binding{pair[1 - write].id()}, binding{classification.id()}};
        const auto classify_target = stores ? detail.framebuffer(std::array{classification, depth, visibility})
                                            : detail.framebuffer(std::array{classification});
        const auto classify_set =
            detail.resource_set(classify_program, classifies.layout(1), std::span{read}.first<1>(), write);
        const auto resolve_target = detail.framebuffer(std::array{slot.color.borrow(), slot.confidence.borrow(),
                                                                  children[0], children[1], children[2], children[3]});
        const auto resolve_set = detail.resource_set(resolve_program, resolves.layout(1), read, write);
        const auto update_target = detail.framebuffer(std::array{pair[write]});
        if (!stores)
            stored.target = detail.framebuffer(std::array{depth, visibility});
        if (write != history.write_index())
            continue;
        draws_ = {temporal_draw{&classifies, classify_target, {{{}, classify_set}}},
                  temporal_draw{&resolves, resolve_target, {{{}, resolve_set}}}, stored};
        draw_count_ = stores ? 2 : 3;
        update_ = {&updates, update_target, {child_set}};
    }
}

void temporal_fine_route::bind(pass_context& context, std::span<const gfx::resource_binding> resolve_inputs) {
    auto& scratch = context.history->scratch();
    const auto bind_inputs = [&](temporal_draw& draw, std::string_view name) {
        // The other slot still binds the outlined color of a frame before the outline changed.
        scratch.release_sets_without(name, resolve_inputs.front().resource);
        draw.sets[0] =
            scratch.resource_set(name, draw.pipeline->layout(0), resolve_inputs, context.history->write_index());
    };
    bind_inputs(draws_[classify], classify_program);
    bind_inputs(draws_[resolve], resolve_program);
}

gfx::set_handle temporal_fine_route::read_set(pass_context& context, std::string_view program,
                                              gfx::layout_handle layout) {
    auto& detail = context.history->detail();
    const auto write = context.history->write_index();
    return detail.resource_set(program, layout,
                               std::array{binding{detail.image(pair_images.at(1 - write)).id()},
                                          binding{detail.image(classification_image).id()}},
                               write);
}

pass_access temporal_fine_update::access(const pass_context& context) const {
    static constexpr std::array reads{resolved_history};
    static constexpr std::array writes{fine_history};
    return {reads, writes, resolves_fine(context)};
}

void temporal_fine_update::record(pass_context& context) {
    resolve_.fine().update().record(context);
    ++context.result.scene_draw_count;
}

} // namespace khaoz::render
