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
                                                                 point_shadow_history& history,
                                                                 point_shadow_skins& skins) {
    reported_ = {};
    if (settings.enabled == 0) {
        disable(renderer, history);
    } else if (base_ || history.layout_pending) {
        apply_layout({renderer, cache, history, skins}, wanted_shape(settings, history.static_requests),
                     history.transient_demand);
    }
    if (base_) {
        reported_.face_resolution = base_->shape.resolution;
        reported_.base_rows = base_->shape.rows;
    }
    if (transient_)
        reported_.transient_rows = transient_->shape.rows;
    if (settings.enabled != 0 && reported_.failure == KHAOZ_RENDER_POINT_SHADOW_NO_FAILURE && face_failure_.rows != 0)
        return face_refusal(false);
    return reported_;
}

khaoz_render_point_shadow_layout point_shadow_atlases::face_refusal(bool log) const noexcept {
    auto result = reported_;
    result.failure = KHAOZ_RENDER_POINT_SHADOW_FRAME_FACES;
    result.requested_face_resolution = base_->shape.resolution;
    result.requested_rows = face_failure_.rows;
    result.static_requests = 0;
    result.log_refusal = log ? 1U : 0U;
    return result;
}

bool point_shadow_atlases::ensure_faces(uint32_t rows) {
    recorded_ = reported_;
    recorded_.log_refusal = 0;
    face_status_changed_ = face_failure_.rows != 0;
    if (rows == 0) {
        face_failure_ = {};
        return true;
    }
    const bool retry = rows != face_failure_.rows;
    if (retry && (attempt(KHAOZ_RENDER_POINT_SHADOW_FRAME_FACES, [&] { faces_->ensure(rows); }) ==
                      KHAOZ_RENDER_POINT_SHADOW_NO_FAILURE ||
                  faces_->use_layout_capacity(rows))) {
        face_failure_ = {};
        return true;
    }
    if (retry)
        face_failure_ = {rows, true};
    face_status_changed_ = true;
    recorded_ = face_refusal(face_failure_.log_pending);
    return false;
}

void point_shadow_atlases::report(refusal failure, bool log) noexcept {
    const bool transient = failure.cause == KHAOZ_RENDER_POINT_SHADOW_TRANSIENT_ATLAS ||
                           failure.cause == KHAOZ_RENDER_POINT_SHADOW_TRANSIENT_FACES ||
                           failure.cause == KHAOZ_RENDER_POINT_SHADOW_TRANSIENT_BINDING;
    reported_.failure = failure.cause;
    reported_.requested_face_resolution = failure.requested.base.resolution;
    reported_.requested_rows = transient ? failure.requested.transient_rows : failure.requested.base.rows;
    reported_.static_requests = failure.statics;
    reported_.log_refusal = log ? 1U : 0U;
}

void point_shadow_atlases::apply_layout(const boundary& next, point_shadow_atlas_shape wanted, uint32_t demand) {
    const bool replace_base = !base_ || base_->shape != wanted;
    const auto live_rows = transient_ ? transient_->shape.rows : 0U;
    const auto rows = replace_base && demand == 0 ? 0U : std::min(wanted.rows, std::max(live_rows, demand));
    const layout_request request{wanted, rows};
    if (rejected_ && rejected_->requested == request) {
        report(*rejected_, false);
        return;
    }
    rejected_.reset();
    if (!replace_base && rows == live_rows)
        return;

    const bool overflow = wanted.rows > point_shadow_row_limit;
    const auto failure = overflow ? KHAOZ_RENDER_POINT_SHADOW_STATIC_CAPACITY : replace(next, request, replace_base);
    if (failure != KHAOZ_RENDER_POINT_SHADOW_NO_FAILURE) {
        if (base_ && base_->shape.rows > wanted.rows)
            try_release(next.renderer, next.history);
        rejected_ = refusal{request, failure, overflow ? next.history.static_requests : 0U};
        report(*rejected_, true);
    }
}

khaoz_render_point_shadow_failure point_shadow_atlases::replace(const boundary& next, layout_request wanted,
                                                                bool replace_base) {
    auto& renderer = next.renderer;
    std::unique_ptr<point_shadow_atlas> replacement;
    std::unique_ptr<point_shadow_face_ring> new_faces;
    if (replace_base) {
        const auto atlas_failure = attempt(KHAOZ_RENDER_POINT_SHADOW_BASE_ATLAS, [&] {
            replacement = std::make_unique<point_shadow_atlas>(renderer.gpu, wanted.base);
        });
        if (atlas_failure != KHAOZ_RENDER_POINT_SHADOW_NO_FAILURE)
            return atlas_failure;
        const auto pipeline_failure = attempt(KHAOZ_RENDER_POINT_SHADOW_FACE_PIPELINE, [&] {
            pipelines_.ensure(renderer, next.cache);
            next.skins.ensure(renderer, next.cache, pipelines_.layout());
        });
        if (pipeline_failure != KHAOZ_RENDER_POINT_SHADOW_NO_FAILURE)
            return pipeline_failure;
        const auto face_failure = attempt(KHAOZ_RENDER_POINT_SHADOW_FACE_BUFFER, [&] {
            new_faces = std::make_unique<point_shadow_face_ring>(renderer.gpu, pipelines_.layout(), wanted.base.rows);
        });
        if (face_failure != KHAOZ_RENDER_POINT_SHADOW_NO_FAILURE)
            return face_failure;
    }

    auto& ring = replace_base ? *new_faces : *faces_;
    std::unique_ptr<point_shadow_atlas> transient;
    auto shortfall = KHAOZ_RENDER_POINT_SHADOW_NO_FAILURE;
    if (wanted.transient_rows != 0) {
        const point_shadow_atlas_shape shape{wanted.base.resolution, wanted.transient_rows};
        shortfall = attempt(KHAOZ_RENDER_POINT_SHADOW_TRANSIENT_ATLAS,
                            [&] { transient = std::make_unique<point_shadow_atlas>(renderer.gpu, shape); });
        if (shortfall == KHAOZ_RENDER_POINT_SHADOW_NO_FAILURE)
            shortfall =
                attempt(KHAOZ_RENDER_POINT_SHADOW_TRANSIENT_FACES, [&] { ring.reserve_transient_rows(shape.rows); });
        if (shortfall != KHAOZ_RENDER_POINT_SHADOW_NO_FAILURE) {
            if (!base_ || wanted.base.rows >= base_->shape.rows)
                return shortfall;
            transient.reset();
        }
    }

    default_binding_refused_ = false;
    const auto cause =
        replace_base ? KHAOZ_RENDER_POINT_SHADOW_BASE_BINDING : KHAOZ_RENDER_POINT_SHADOW_TRANSIENT_BINDING;
    const auto failure = attempt(
        cause, [&] { bind_point_atlases(renderer, replace_base ? replacement.get() : base_.get(), transient.get()); });
    if (failure != KHAOZ_RENDER_POINT_SHADOW_NO_FAILURE) {
        ring.discard_pending();
        return failure;
    }

    ring.commit_layout();
    if (replace_base) {
        base_ = std::move(replacement);
        faces_ = std::move(new_faces);
        next.history.slots.install(wanted.base.rows);
    }
    transient_ = std::move(transient);
    face_failure_ = {};
    return shortfall;
}

void point_shadow_atlases::disable(renderer_state& renderer, point_shadow_history& history) {
    history.layout_pending = false;
    history.static_requests = 0;
    history.transient_demand = 0;
    rejected_.reset();
    face_failure_ = {};
    if (!base_)
        return;
    const bool already_refused = default_binding_refused_;
    if (!try_release(renderer, history))
        report({{}, KHAOZ_RENDER_POINT_SHADOW_DEFAULT_BINDING}, !already_refused);
}

bool point_shadow_atlases::try_release(renderer_state& renderer, point_shadow_history& history) {
    if (default_binding_refused_)
        return false;
    const auto failure =
        attempt(KHAOZ_RENDER_POINT_SHADOW_DEFAULT_BINDING, [&] { bind_point_atlases(renderer, nullptr, nullptr); });
    default_binding_refused_ = failure != KHAOZ_RENDER_POINT_SHADOW_NO_FAILURE;
    if (default_binding_refused_)
        return false;
    face_failure_ = {};
    faces_.reset();
    transient_.reset();
    base_.reset();
    history.slots.install(0);
    return true;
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
