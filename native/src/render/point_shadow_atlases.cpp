#include "point_shadow_atlases.hpp"

#include "gfx/error.hpp"

#include "renderer_state.hpp"

#include <algorithm>
#include <array>
#include <new>
#include <utility>

namespace khaoz::render {
namespace {

using enum gfx::pixel_format;
using enum gfx::texture_usage;

constexpr uint32_t atlas_extent = 16384;

point_shadow_atlas_shape wanted_shape(const khaoz_render_point_shadow_settings& settings,
                                      uint32_t static_requests) noexcept {
    const auto reserve = std::min({settings.row_floor, settings.dynamic_budget,
                                   point_shadow_row_limit - std::min(static_requests, point_shadow_row_limit)});
    const auto rows = std::max(settings.row_floor, static_requests + reserve);
    const auto resolution =
        std::max(64U, std::min({settings.face_resolution, atlas_extent / rows, atlas_extent / point_shadow_faces}));
    return {resolution, rows};
}

bool try_replace(const auto& attempt) {
    try {
        attempt();
        return true;
    } catch (const gfx::error& error) {
        if (error.refusal.reason == KHAOZ_GPU_REASON_DEVICE_LOST)
            throw;
        return false;
    } catch (const std::bad_alloc&) {
        return false;
    }
}

void bind_point_atlases(renderer_state& renderer, const point_shadow_atlas* base, const point_shadow_atlas* transient) {
    auto bindings = renderer.rigid.bindings();
    const auto texture = [&](const point_shadow_atlas* atlas, uint32_t binding) {
        return atlas != nullptr ? atlas->color.borrow().id() : renderer.rigid.placeholder(binding).id();
    };
    bindings.publish(rigid_binding_owner::point_shadows, 9, {texture(base, 9)});
    bindings.publish(rigid_binding_owner::point_shadows, 10, {texture(transient, 10)});
    renderer.assets.replace_material_bindings(bindings);
}

} // namespace

point_shadow_atlas::point_shadow_atlas(gfx::device gpu, point_shadow_atlas_shape requested)
    : shape(requested), color(gpu.create_texture({width(), height(), r32_float, render_target | sampled})),
      depth(gpu.create_texture({width(), height(), d32_float_s8_uint, depth_stencil})),
      framebuffer(gpu.create_framebuffer(std::array{color.borrow()}, depth.borrow())) {}

void point_shadow_atlas::abandon() noexcept {
    framebuffer.abandon();
    depth.abandon();
    color.abandon();
}

khaoz_render_point_shadow_layout point_shadow_atlases::configure(renderer_state& renderer,
                                                                 const khaoz_render_point_shadow_settings& settings,
                                                                 point_shadow_history& history) {
    const auto demand = std::exchange(history.transient_demand, 0);
    flags_ = 0;
    if (settings.enabled == 0) {
        disable(renderer, history);
        return layout();
    }
    const auto wanted = wanted_shape(settings, history.static_requests);
    if (rejected_base_ != wanted)
        rejected_base_.reset();
    if (base_ && base_->shape == wanted) {
        grow_transient(renderer, demand);
    } else if (base_ || history.layout_pending) {
        replace_base(renderer, wanted, history, demand);
    }
    return layout();
}

void point_shadow_atlases::replace_base(renderer_state& renderer, point_shadow_atlas_shape wanted,
                                        point_shadow_history& history, uint32_t demand) {
    if (rejected_base_ == wanted || wanted.rows > point_shadow_row_limit) {
        rejected_base_ = wanted;
        flags_ |= KHAOZ_RENDER_POINT_BASE_REFUSED;
        return;
    }

    std::unique_ptr<point_shadow_atlas> replacement;
    if (!try_replace([&] { replacement = std::make_unique<point_shadow_atlas>(renderer.gpu, wanted); })) {
        rejected_base_ = wanted;
        flags_ |= KHAOZ_RENDER_POINT_BASE_REFUSED;
        return;
    }

    const auto live = transient_ ? transient_->shape.rows : 0U;
    const auto rows = demand == 0 ? 0U : std::min(wanted.rows, std::max(live, demand));
    const point_shadow_atlas_shape transient_shape{wanted.resolution, rows};
    if (rejected_transient_ != transient_shape)
        rejected_transient_.reset();
    std::unique_ptr<point_shadow_atlas> transient;
    if (rows != 0 && (rejected_transient_ == transient_shape || !try_replace([&] {
                          transient = std::make_unique<point_shadow_atlas>(renderer.gpu, transient_shape);
                      }))) {
        flags_ |= KHAOZ_RENDER_POINT_TRANSIENT_REFUSED;
        rejected_transient_ = transient_shape;
    }
    if (!try_replace([&] { bind_point_atlases(renderer, replacement.get(), transient.get()); })) {
        flags_ = KHAOZ_RENDER_POINT_BASE_REFUSED;
        rejected_base_ = wanted;
        return;
    }

    base_ = std::move(replacement);
    transient_ = std::move(transient);
    history.slots.install(wanted.rows);
}

void point_shadow_atlases::grow_transient(renderer_state& renderer, uint32_t demand) {
    const auto base = base_->shape;
    const point_shadow_atlas_shape wanted{base.resolution, std::min(base.rows, demand)};
    if (rejected_transient_ != wanted)
        rejected_transient_.reset();
    if (wanted.rows <= (transient_ ? transient_->shape.rows : 0U))
        return;
    if (rejected_transient_ == wanted || !try_replace([&] {
            auto replacement = std::make_unique<point_shadow_atlas>(renderer.gpu, wanted);
            bind_point_atlases(renderer, base_.get(), replacement.get());
            transient_ = std::move(replacement);
        })) {
        rejected_transient_ = wanted;
        flags_ |= KHAOZ_RENDER_POINT_TRANSIENT_REFUSED;
    }
}

void point_shadow_atlases::disable(renderer_state& renderer, point_shadow_history& history) {
    history.layout_pending = false;
    history.static_requests = 0;
    rejected_base_.reset();
    rejected_transient_.reset();
    if (!base_)
        return;
    if (!try_replace([&] { bind_point_atlases(renderer, nullptr, nullptr); })) {
        flags_ |= KHAOZ_RENDER_POINT_BASE_REFUSED;
        return;
    }
    transient_.reset();
    base_.reset();
    history.slots.install(0);
}

khaoz_render_point_shadow_layout point_shadow_atlases::layout() const noexcept {
    return {base_ ? base_->shape.resolution : 0U, base_ ? base_->shape.rows : 0U,
            transient_ ? transient_->shape.rows : 0U, flags_};
}

void point_shadow_atlases::abandon() noexcept {
    if (base_)
        base_->abandon();
    if (transient_)
        transient_->abandon();
}

} // namespace khaoz::render
