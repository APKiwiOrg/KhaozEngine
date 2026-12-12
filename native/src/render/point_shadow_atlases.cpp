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
using enum khaoz_render_point_shadow_failure;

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

khaoz_render_point_shadow_failure attempt(khaoz_render_point_shadow_failure cause, const auto& operation) {
    try {
        operation();
        return KHAOZ_RENDER_POINT_SHADOW_NO_FAILURE;
    } catch (const gfx::error& error) {
        if (error.refusal.reason == KHAOZ_GPU_REASON_DEVICE_LOST)
            throw;
        if (cause == KHAOZ_RENDER_POINT_SHADOW_FACE_BUFFER && error.action == gfx::operation::create_set)
            return KHAOZ_RENDER_POINT_SHADOW_FACE_SET;
        return cause;
    } catch (const frame_program_failure& error) {
        if (error.refusal.gpu_refusal.reason == KHAOZ_GPU_REASON_DEVICE_LOST)
            throw;
        return cause;
    } catch (const std::bad_alloc&) {
        return cause;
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

khaoz_render_point_shadow_layout point_shadow_atlases::configure(renderer_state& renderer, frame_pipeline_cache& cache,
                                                                 const khaoz_render_point_shadow_settings& settings,
                                                                 point_shadow_history& history) {
    const auto demand = std::exchange(history.transient_demand, 0);
    reported_ = {};
    if (settings.enabled == 0) {
        disable(renderer, history);
    } else {
        const auto wanted = wanted_shape(settings, history.static_requests);
        if (rejected_base_ && rejected_base_->requested != wanted)
            rejected_base_.reset();
        if (base_ && base_->shape == wanted)
            grow_transient(renderer, demand);
        else if (base_ || history.layout_pending)
            replace_base({renderer, cache, history}, wanted, demand);
    }
    if (base_) {
        reported_.face_resolution = base_->shape.resolution;
        reported_.base_rows = base_->shape.rows;
    }
    if (transient_)
        reported_.transient_rows = transient_->shape.rows;
    return reported_;
}

void point_shadow_atlases::report(refusal failure, bool log) noexcept {
    reported_.failure = failure.cause;
    reported_.requested_face_resolution = failure.requested.resolution;
    reported_.requested_rows = failure.requested.rows;
    reported_.static_requests = failure.statics;
    reported_.log_refusal = log ? 1U : 0U;
}

void point_shadow_atlases::reject_base(refusal failure) noexcept {
    rejected_base_ = failure;
    report(failure, true);
}

void point_shadow_atlases::replace_base(const boundary& next, point_shadow_atlas_shape wanted, uint32_t demand) {
    if (rejected_base_) {
        report(*rejected_base_, false);
        return;
    }
    if (wanted.rows > point_shadow_row_limit) {
        reject_base({wanted, KHAOZ_RENDER_POINT_SHADOW_STATIC_CAPACITY, next.history.static_requests});
        return;
    }

    auto& renderer = next.renderer;
    std::unique_ptr<point_shadow_atlas> replacement;
    const auto atlas_failure = attempt(KHAOZ_RENDER_POINT_SHADOW_BASE_ATLAS, [&] {
        replacement = std::make_unique<point_shadow_atlas>(renderer.gpu, wanted);
    });
    if (atlas_failure != KHAOZ_RENDER_POINT_SHADOW_NO_FAILURE) {
        reject_base({wanted, atlas_failure});
        return;
    }
    const auto pipeline_failure =
        attempt(KHAOZ_RENDER_POINT_SHADOW_FACE_PIPELINE, [&] { pipelines_.ensure(renderer, next.cache); });
    if (pipeline_failure != KHAOZ_RENDER_POINT_SHADOW_NO_FAILURE) {
        reject_base({wanted, pipeline_failure});
        return;
    }
    std::unique_ptr<point_shadow_face_ring> faces;
    const auto face_failure = attempt(KHAOZ_RENDER_POINT_SHADOW_FACE_BUFFER, [&] {
        faces = std::make_unique<point_shadow_face_ring>(renderer.gpu, pipelines_.layout());
    });
    if (face_failure != KHAOZ_RENDER_POINT_SHADOW_NO_FAILURE) {
        reject_base({wanted, face_failure});
        return;
    }

    const auto live = transient_ ? transient_->shape.rows : 0U;
    const auto rows = demand == 0 ? 0U : std::min(wanted.rows, std::max(live, demand));
    const point_shadow_atlas_shape transient_shape{wanted.resolution, rows};
    if (rejected_transient_ && rejected_transient_->requested != transient_shape)
        rejected_transient_.reset();
    std::unique_ptr<point_shadow_atlas> transient;
    auto transient_failure = KHAOZ_RENDER_POINT_SHADOW_NO_FAILURE;
    if (rows != 0 && !rejected_transient_)
        transient_failure = attempt(KHAOZ_RENDER_POINT_SHADOW_TRANSIENT_ATLAS, [&] {
            transient = std::make_unique<point_shadow_atlas>(renderer.gpu, transient_shape);
        });

    const auto binding_failure = attempt(KHAOZ_RENDER_POINT_SHADOW_BASE_BINDING,
                                         [&] { bind_point_atlases(renderer, replacement.get(), transient.get()); });
    if (binding_failure != KHAOZ_RENDER_POINT_SHADOW_NO_FAILURE) {
        reject_base({wanted, binding_failure});
        return;
    }

    base_ = std::move(replacement);
    transient_ = std::move(transient);
    faces_ = std::move(faces);
    next.history.slots.install(wanted.rows);
    default_binding_refused_ = false;
    if (rejected_transient_) {
        report(*rejected_transient_, false);
    } else if (transient_failure != KHAOZ_RENDER_POINT_SHADOW_NO_FAILURE) {
        rejected_transient_ = refusal{transient_shape, transient_failure};
        report(*rejected_transient_, true);
    }
}

void point_shadow_atlases::grow_transient(renderer_state& renderer, uint32_t demand) {
    const auto base = base_->shape;
    const point_shadow_atlas_shape wanted{base.resolution, std::min(base.rows, demand)};
    if (rejected_transient_ && rejected_transient_->requested != wanted)
        rejected_transient_.reset();
    if (wanted.rows <= (transient_ ? transient_->shape.rows : 0U))
        return;
    if (rejected_transient_) {
        report(*rejected_transient_, false);
        return;
    }
    std::unique_ptr<point_shadow_atlas> replacement;
    auto failure = attempt(KHAOZ_RENDER_POINT_SHADOW_TRANSIENT_ATLAS,
                           [&] { replacement = std::make_unique<point_shadow_atlas>(renderer.gpu, wanted); });
    if (failure == KHAOZ_RENDER_POINT_SHADOW_NO_FAILURE)
        failure = attempt(KHAOZ_RENDER_POINT_SHADOW_TRANSIENT_BINDING,
                          [&] { bind_point_atlases(renderer, base_.get(), replacement.get()); });
    if (failure != KHAOZ_RENDER_POINT_SHADOW_NO_FAILURE) {
        rejected_transient_ = refusal{wanted, failure};
        report(*rejected_transient_, true);
        return;
    }
    transient_ = std::move(replacement);
    default_binding_refused_ = false;
}

void point_shadow_atlases::disable(renderer_state& renderer, point_shadow_history& history) {
    history.layout_pending = false;
    history.static_requests = 0;
    rejected_base_.reset();
    rejected_transient_.reset();
    if (!base_)
        return;
    if (!default_binding_refused_) {
        const auto failure =
            attempt(KHAOZ_RENDER_POINT_SHADOW_DEFAULT_BINDING, [&] { bind_point_atlases(renderer, nullptr, nullptr); });
        default_binding_refused_ = failure != KHAOZ_RENDER_POINT_SHADOW_NO_FAILURE;
    }
    if (default_binding_refused_) {
        report({{}, KHAOZ_RENDER_POINT_SHADOW_DEFAULT_BINDING}, false);
        return;
    }
    faces_.reset();
    transient_.reset();
    base_.reset();
    history.slots.install(0);
}

void point_shadow_atlases::abandon() noexcept {
    if (faces_)
        faces_->abandon();
    if (base_)
        base_->abandon();
    if (transient_)
        transient_->abandon();
    pipelines_.abandon();
}

} // namespace khaoz::render
