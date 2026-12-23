#include "temporal_state.hpp"

#include "frame_math.hpp"
#include "frame_packet.hpp"

#include <algorithm>
#include <bit>
#include <cmath>
#include <cstring>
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

constexpr auto row_bytes = sizeof(khaoz_render_rigid_instance);

bool eligible(const khaoz_render_rigid_instance& row) noexcept {
    return row.motion_key != 0 && (row.flags & KHAOZ_RENDER_RIGID_SHADOW_ONLY) == 0 &&
           (row.flags & KHAOZ_RENDER_RIGID_SKIP_MOTION_WRITE) == 0;
}

} // namespace

uint32_t motion_submissions::generation::reserve(std::span<const std::byte> rows) {
    uint32_t count = 0;
    while (!rows.empty()) {
        khaoz_render_rigid_instance row{};
        std::memcpy(&row, rows.data(), row_bytes);
        rows = rows.subspan(row_bytes);
        count += static_cast<uint32_t>(eligible(row));
    }
    if (count > entries_.size())
        entries_.resize(count);
    const auto buckets = count == 0 ? 0U : std::bit_ceil(std::size_t{count} * 2);
    if (buckets > buckets_.size())
        buckets_.resize(buckets);
    return count;
}

std::size_t motion_submissions::generation::bucket(uint64_t key) const noexcept {
    auto slot = frame_key_bucket(key, mask_);
    while (buckets_[slot] != UINT32_MAX && entries_[buckets_[slot]].key != key)
        slot = (slot + 1) & mask_;
    return slot;
}

const motion_submissions::pose* motion_submissions::generation::find(uint64_t key) const noexcept {
    if (used_ == 0 || key == 0)
        return nullptr;
    const auto index = buckets_[bucket(key)];
    return index == UINT32_MAX ? nullptr : &entries_[index];
}

void motion_submissions::generation::collect(std::span<const std::byte> rows, uint32_t count) noexcept {
    used_ = 0;
    if (count == 0)
        return;
    const auto buckets = std::bit_ceil(std::size_t{count} * 2);
    mask_ = buckets - 1;
    std::fill_n(buckets_.begin(), buckets, UINT32_MAX);
    while (!rows.empty()) {
        khaoz_render_rigid_instance row{};
        std::memcpy(&row, rows.data(), row_bytes);
        rows = rows.subspan(row_bytes);
        if (!eligible(row))
            continue;
        auto& index = buckets_[bucket(row.motion_key)];
        if (index == UINT32_MAX) {
            index = used_++;
            entries_[index].key = row.motion_key;
        }
        auto& item = entries_[index];
        std::ranges::copy(row.transform, item.world.begin());
        item.anchored = (row.flags & KHAOZ_RENDER_RIGID_ANCHORED) != 0;
        item.anchor = {row.anchor_x, row.anchor_y, row.anchor_z};
    }
}

void motion_submissions::prepare(const frame_packet& packet, prepared_frame& frame) {
    const auto& view = frame.view;
    auto& state = frame.temporal;
    auto& d = state.primary.diagnostics;
    auto& motion = frame.images.motion;
    motion.slots.clear();
    motion.transforms.clear();
    const auto& keys = frame.images.rigid.motion_keys;
    const bool advance = index_ != view.frame_index;
    const bool swap_at_begin = packet.temporal.active_at_begin != 0;
    const auto replay = advance && swap_at_begin ? packet.previous_rigid : std::span<const std::byte>{};

    // Finish all growth before overwriting the submissions of a still-recordable packet.
    motion.slots.reserve(keys.size());
    motion.transforms.reserve(keys.size());
    const auto count = state.active() ? pending_.reserve(packet.rigid) : 0U;
    const auto missed = replay_.reserve(replay);
    pending_.collect(packet.rigid, count);
    replay_.collect(replay, missed);
    prepared_index_ = view.frame_index;
    carry_ = swap_at_begin && replay.empty() && index_ &&
             static_cast<uint64_t>(*index_) + 1U == static_cast<uint64_t>(view.frame_index);
    if (!state.active())
        return;
    if (state.first) {
        d.keyed_rigid = count;
        d.collisions = count - pending_.size();
    }
    const auto& incoming = carry_ ? current_ : replay_;
    const auto& prior = advance ? incoming : previous_;
    const auto& previous = state.primary.previous;
    std::ranges::copy(view.view_projection, motion.frame.begin());
    std::ranges::copy(previous ? previous->view_projection : view.view_projection, motion.frame.begin() + 16);
    motion.frame[32] = previous ? 1.0F : 0.0F;
    for (const auto key : keys) {
        const auto* source = previous ? prior.find(key) : nullptr;
        if (source == nullptr) {
            motion.slots.push_back(-1.0F);
            continue;
        }
        motion.slots.push_back(static_cast<float>(motion.transforms.size()));
        auto& world = motion.transforms.emplace_back(source->world);
        for (std::size_t axis = 0; axis < 3; ++axis) {
            const auto local = world[12 + axis];
            const auto origin = view.render_origin[axis];
            world[12 + axis] = source->anchored ? anchor_relative(source->anchor[axis], origin, local) : local - origin;
        }
    }
}

void motion_submissions::note_recorded() noexcept {
    if (!prepared_index_)
        return;
    if (index_ != prepared_index_)
        std::swap(previous_, carry_ ? current_ : replay_);
    std::swap(current_, pending_);
    index_ = std::exchange(prepared_index_, std::nullopt);
}

motion_images motion_images::without_history() const {
    motion_images result;
    std::copy_n(frame.begin(), 16, result.frame.begin());
    std::copy_n(frame.begin(), 16, result.frame.begin() + 16);
    result.slots.assign(slots.size(), -1.0F);
    return result;
}

uint32_t motion_images::bytes() const noexcept {
    return static_cast<uint32_t>(sizeof(frame) + slots.size() * sizeof(float) +
                                 transforms.size() * sizeof(transforms[0]));
}

} // namespace khaoz::render
