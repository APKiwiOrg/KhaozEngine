#include "ambient_occlusion_fallback.hpp"

#include "frame_packet.hpp"

#include <type_traits>
#include <utility>

namespace khaoz::render {

void ambient_occlusion_fallback::prepare(const frame_packet& packet, prepared_frame& frame,
                                         motion_submissions& submissions, const temporal_latch* last) {
    temporal_ = {};
    images_.reset();
    if (!frame.images.ambient_occlusion.requested) {
        submissions.prepare(packet, frame);
        return;
    }

    auto plain = packet;
    plain.temporal.ao_radius = 0.0F;
    plain.temporal.ao_strength = 0.0F;
    auto view = frame.view;
    temporal_.latch(plain, view, last);
    auto& motion = frame.images.motion;
    const bool splits = temporal_.primary.previous.has_value() != frame.temporal.primary.previous.has_value();
    if (splits) {
        // Grow here, because a failed second pack would leave the submissions ahead of the published frame.
        const auto rows = frame.images.rigid.motion_keys.size();
        images_.emplace();
        images_->motion.slots.reserve(rows);
        images_->motion.transforms.reserve(rows);
        images_->resolve.pack(temporal_, frame.view, frame.post, packet.temporal_resolve);
    }
    submissions.prepare(packet, frame);
    if (splits) {
        std::swap(temporal_, frame.temporal);
        std::swap(images_->motion, motion);
        submissions.prepare(packet, frame);
        std::swap(temporal_, frame.temporal);
        std::swap(images_->motion, motion);
    }
    auto& state = temporal_.primary.diagnostics;
    state.keyed_rigid = frame.temporal.primary.diagnostics.keyed_rigid;
    state.collisions = frame.temporal.primary.diagnostics.collisions;
}

void ambient_occlusion_fallback::apply(prepared_frame& frame) noexcept {
    static_assert(std::is_nothrow_copy_assignable_v<temporal_frame>);
    static_assert(std::is_nothrow_move_assignable_v<motion_images>);
    static_assert(std::is_nothrow_copy_assignable_v<temporal_resolve_images>);
    if (!frame.images.ambient_occlusion.requested)
        return;
    frame.images.ambient_occlusion = {};
    frame.required_features &= ~(UINT64_C(1) << (static_cast<uint32_t>(KHAOZ_RENDER_FEATURE_AMBIENT_OCCLUSION) - 1U));
    frame.temporal = temporal_;
    if (images_) {
        frame.images.motion = std::move(images_->motion);
        frame.images.temporal_resolve = images_->resolve;
    }
    images_.reset();
}

} // namespace khaoz::render
