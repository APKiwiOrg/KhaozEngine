#include "temporal_state.hpp"

#include "frame_math.hpp"
#include "frame_packet.hpp"

#include <algorithm>
#include <cmath>
#include <utility>

namespace khaoz::render {
namespace {

uint32_t phase_count(float ratio) noexcept {
    if (!(ratio > 1.0F))
        return 8;
    const auto scale = std::min(4.0F, ratio);
    return static_cast<uint32_t>(std::ceil(8.0F * scale * scale));
}

float offset(uint32_t index, uint32_t radix) noexcept {
    float fraction = 1.0F;
    float sum = 0.0F;
    for (; index != 0; index /= radix) {
        fraction /= static_cast<float>(radix);
        sum += fraction * static_cast<float>(index % radix);
    }
    return sum - 0.5F;
}

void jitter(khaoz_render_frame_view& view, float x, float y) noexcept {
    view.jitter_pixels[0] = x;
    view.jitter_pixels[1] = y;
    const bool area = view.internal_width > 0 && view.internal_height > 0 && (x != 0 || y != 0);
    view.jitter_clip[0] = area ? 2.0F * x / static_cast<float>(view.internal_width) : 0.0F;
    view.jitter_clip[1] = area ? -2.0F * y / static_cast<float>(view.internal_height) : 0.0F;
}

bool cell_step(float step) noexcept { return step == 0.0F || std::abs(step) == 128.0F; }

khaoz_render_temporal_reset reset(const temporal_latch& now, const temporal_latch* last) noexcept {
    if (!now.diagnostics.active || last == nullptr || !last->diagnostics.active)
        return KHAOZ_RENDER_RESET_FIRST_FRAME;
    if (now.hdr != last->hdr)
        return KHAOZ_RENDER_RESET_DEVICE;
    const auto& a = now.settings;
    const auto& b = last->settings;
    if (a.aa_mode != b.aa_mode || a.ssaa_factor != b.ssaa_factor ||
        now.quality.sample_count != last->quality.sample_count ||
        ((now.quality.flags ^ last->quality.flags) & KHAOZ_RENDER_QUALITY_FXAA) != 0)
        return KHAOZ_RENDER_RESET_ANTI_ALIASING;
    if (now.quality.render_scale != last->quality.render_scale || a.viewport_scale != b.viewport_scale ||
        a.upscale_ratio != b.upscale_ratio)
        return KHAOZ_RENDER_RESET_RENDER_SCALE;
    const auto& current = now.view;
    const auto& prior = last->view;
    if (current.internal_width != prior.internal_width || current.internal_height != prior.internal_height ||
        current.display_width != prior.display_width || current.display_height != prior.display_height)
        return KHAOZ_RENDER_RESET_RESIZE;
    if (a.history_detail != b.history_detail)
        return KHAOZ_RENDER_RESET_DETAIL;
    if (a.ao_radius != b.ao_radius || a.ao_strength != b.ao_strength)
        return KHAOZ_RENDER_RESET_AMBIENT_OCCLUSION;
    if (current.camera_cut != 0)
        return KHAOZ_RENDER_RESET_CUT_REQUESTED;
    const auto travel = xyz(current.camera_position) - xyz(prior.camera_position);
    const auto step = xyz(current.render_origin) - xyz(prior.render_origin);
    if (a.turn_cut != 0 || std::sqrt(dot(travel, travel)) > a.cut_distance || !cell_step(step[0]) || step[1] != 0.0F ||
        !cell_step(step[2]))
        return KHAOZ_RENDER_RESET_CUT_DETECTED;
    return KHAOZ_RENDER_RESET_NONE;
}

khaoz_render_frame_view rebase(khaoz_render_frame_view prior, const temporal_latch& now) noexcept {
    const auto step = xyz(now.view.render_origin) - xyz(prior.render_origin);
    if (step == frame_vec3{})
        return prior;
    const std::array<float, 16> translation{1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, step[0], step[1], step[2], 1};
    const bool fused = now.settings.fused_transforms != 0;
    std::ranges::copy(frame_multiply(translation, prior.view, fused), prior.view);
    std::ranges::copy(frame_multiply(translation, prior.view_projection, fused), prior.view_projection);
    std::ranges::copy(now.view.render_origin, prior.render_origin);
    return prior;
}

} // namespace

void temporal_frame::latch(const frame_packet& packet, khaoz_render_frame_view& view,
                           const temporal_latch* last) noexcept {
    first = last == nullptr || last->view.frame_index != view.frame_index;
    if (!first) {
        primary = *last;
        const auto& d = primary.diagnostics;
        jitter(view, primary.resolves ? 0.0F : d.jitter_x, primary.resolves ? 0.0F : d.jitter_y);
        return;
    }
    primary = {};
    primary.quality = packet.quality;
    primary.settings = packet.temporal;
    primary.hdr = (packet.post.flags & KHAOZ_RENDER_POST_HDR) != 0;
    constexpr uint32_t temporal_aa = 4;
    primary.resolves =
        (packet.quality.flags & KHAOZ_RENDER_QUALITY_TEMPORAL_RESOLVE) != 0 || packet.temporal.aa_mode == temporal_aa;
    auto& d = primary.diagnostics;
    d.frame_index = view.frame_index;
    d.resolve_index = -1;
    d.write_index = 1;
    d.active = (packet.quality.flags & KHAOZ_RENDER_QUALITY_MOTION) != 0;
    d.debug_mode = packet.debug.mode;
    d.aa_mode = packet.temporal.aa_mode;
    d.preset = packet.temporal.preset;
    d.history_detail = packet.temporal.history_detail;
    d.detail_fallback = packet.temporal.detail_fallback;
    d.phase_count = phase_count(packet.temporal.display_over_internal);
    const int64_t phase = d.frame_index % d.phase_count;
    d.phase = static_cast<uint32_t>(phase < 0 ? phase + d.phase_count : phase);
    if (active()) {
        d.jitter_x = offset(d.phase + 1, 2);
        d.jitter_y = offset(d.phase + 1, 3);
    }
    jitter(view, d.jitter_x, d.jitter_y);
    primary.view = view;
    d.internal_width = view.internal_width;
    d.internal_height = view.internal_height;
    d.display_width = view.display_width;
    d.display_height = view.display_height;
    const auto reason = reset(primary, last);
    if (reason == KHAOZ_RENDER_RESET_NONE && last != nullptr) {
        d.history_valid = 1;
        d.last_reset = last->diagnostics.last_reset;
        primary.previous = rebase(last->view, primary);
    } else {
        d.last_reset = static_cast<uint32_t>(reason);
    }
}

namespace {

using view_origin = std::span<const float, 3>;

void move_to(view_origin origin, std::array<float, 16>& world) noexcept {
    for (std::size_t axis = 0; axis < origin.size(); ++axis)
        world[12 + axis] -= origin[axis];
}

void read_rigid(motion_images& motion, std::span<const uint64_t> keys, const rigid_poses* prior, view_origin origin) {
    for (const auto key : keys) {
        const auto* source = prior != nullptr ? prior->find(key) : nullptr;
        if (source == nullptr) {
            motion.slots.push_back(-1.0F);
            continue;
        }
        motion.slots.push_back(static_cast<float>(motion.transforms.size()));
        auto& world = motion.transforms.emplace_back(source->world);
        if (!source->anchored) {
            move_to(origin, world);
            continue;
        }
        for (std::size_t axis = 0; axis < origin.size(); ++axis)
            world[12 + axis] = anchor_relative(source->anchor[axis], origin[axis], world[12 + axis]);
    }
}

void read_skins(motion_images& motion, std::span<const packed_skin> kept, const skin_poses* prior, view_origin origin) {
    for (const auto& skin : kept) {
        auto& last = motion.skins.emplace_back();
        const auto* source = prior != nullptr ? prior->find(skin.motion_key) : nullptr;
        // Another bone count means that the key moved to another mesh.
        if (source == nullptr || source->bone_count != skin.bone_count)
            continue;
        const auto bones = prior->bones(*source);
        last = skin_pose{source->world, static_cast<uint32_t>(motion.bones.size()), source->bone_count};
        move_to(origin, last->world);
        motion.bones.insert(motion.bones.end(), bones.begin(), bones.end());
    }
}

} // namespace

void motion_submissions::prepare(const frame_packet& packet, prepared_frame& frame) {
    const auto& view = frame.view;
    auto& state = frame.temporal;
    auto& d = state.primary.diagnostics;
    auto& motion = frame.images.motion;
    motion.clear();
    const bool advance = index_ != view.frame_index;
    const bool swap_at_begin = packet.temporal.active_at_begin != 0;
    const bool replays = advance && swap_at_begin;
    const auto missed_rigid = replays ? packet.previous_rigid : std::span<const std::byte>{};
    const auto missed_skins = replays ? skin_rows{packet.previous_skins, packet.previous_bones} : skin_rows{};
    const auto submitted_rigid = state.active() ? packet.rigid : std::span<const std::byte>{};
    const auto submitted_skins = state.active() ? skin_rows{packet.skins, packet.bone_palette} : skin_rows{};

    // Finish all growth before overwriting the submissions of a still-recordable packet.
    motion.reserve(frame.images.rigid.motion_keys.size(), frame.images.skins);
    const auto rigid_count = rigid_.pending.reserve(submitted_rigid);
    const auto skin_count = skins_.pending.reserve(submitted_skins);
    const auto missed_rigid_count = rigid_.replay.reserve(missed_rigid);
    const auto missed_skin_count = skins_.replay.reserve(missed_skins);
    rigid_.pending.collect(submitted_rigid, rigid_count);
    skins_.pending.collect(submitted_skins, skin_count);
    rigid_.replay.collect(missed_rigid, missed_rigid_count);
    skins_.replay.collect(missed_skins, missed_skin_count);
    prepared_index_ = view.frame_index;
    const bool follows =
        swap_at_begin && index_ && static_cast<uint64_t>(*index_) + 1U == static_cast<uint64_t>(view.frame_index);
    rigid_.carry = follows && missed_rigid.empty();
    skins_.carry = follows && missed_skins.rows.empty();
    if (!state.active())
        return;
    if (state.first) {
        d.keyed_rigid = rigid_count;
        d.keyed_skinned = skin_count;
        d.collisions = (rigid_count - rigid_.pending.size()) + (skin_count - skins_.pending.size());
    }
    const auto& previous = state.primary.previous;
    std::ranges::copy(view.view_projection, motion.frame.begin());
    std::ranges::copy(previous ? previous->view_projection : view.view_projection, motion.frame.begin() + 16);
    motion.frame[32] = previous ? 1.0F : 0.0F;
    read_rigid(motion, frame.images.rigid.motion_keys, previous ? &rigid_.prior(advance) : nullptr, view.render_origin);
    read_skins(motion, frame.images.skins.skins, previous ? &skins_.prior(advance) : nullptr, view.render_origin);
}

void motion_submissions::note_recorded() noexcept {
    if (!prepared_index_)
        return;
    const bool advance = index_ != prepared_index_;
    rigid_.note_recorded(advance);
    skins_.note_recorded(advance);
    index_ = std::exchange(prepared_index_, std::nullopt);
}

void motion_images::clear() noexcept {
    slots.clear();
    transforms.clear();
    skins.clear();
    bones.clear();
}

void motion_images::reserve(std::size_t rigid_rows, const packed_skins& kept) {
    slots.reserve(rigid_rows);
    transforms.reserve(rigid_rows);
    skins.reserve(kept.skins.size());
    // A skin reads a last pose only with as many bones as its own.
    bones.reserve(kept.bones.size());
}

motion_images motion_images::without_history() const {
    motion_images result;
    std::copy_n(frame.begin(), 16, result.frame.begin());
    std::copy_n(frame.begin(), 16, result.frame.begin() + 16);
    result.slots.assign(slots.size(), -1.0F);
    result.skins.resize(skins.size());
    return result;
}

uint32_t motion_images::bytes() const noexcept {
    return static_cast<uint32_t>(sizeof(frame) + slots.size() * sizeof(float) +
                                 transforms.size() * sizeof(transforms[0]));
}

} // namespace khaoz::render
