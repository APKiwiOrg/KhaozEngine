#include "voice_table.hpp"

#include "audio_tokens.hpp"
#include "mix_samples.hpp"

#include <limits>
#include <numbers>
#include <utility>

namespace khaoz::audio {
namespace {

struct Vec3 {
    double x;
    double y;
    double z;

    explicit Vec3(const khaoz_audio_vec3& value) : x(value.x), y(value.y), z(value.z) {}
    Vec3(double x_value, double y_value, double z_value) : x(x_value), y(y_value), z(z_value) {}

    Vec3 operator-(const Vec3& other) const noexcept { return {x - other.x, y - other.y, z - other.z}; }
    Vec3 cross(const Vec3& other) const noexcept {
        return {y * other.z - z * other.y, z * other.x - x * other.z, x * other.y - y * other.x};
    }
    double dot(const Vec3& other) const noexcept { return x * other.x + y * other.y + z * other.z; }
    double length() const noexcept { return std::sqrt(dot(*this)); }
};

bool finite(const khaoz_audio_vec3& value) noexcept {
    return std::isfinite(value.x) && std::isfinite(value.y) && std::isfinite(value.z);
}

bool valid_curve(const khaoz_audio_attenuation& curve) noexcept {
    return std::isfinite(curve.reference_distance) && curve.reference_distance > 0 &&
           std::isfinite(curve.rolloff_factor) && curve.rolloff_factor >= 0 && std::isfinite(curve.max_distance) &&
           curve.max_distance >= curve.reference_distance;
}

StereoFrame voice_gains(const ClipData& clip, const khaoz_audio_play_desc& settings,
                        const khaoz_audio_listener& listener) noexcept {
    if (clip.channels == mix_channels) {
        return {settings.gain, settings.gain};
    }
    double lateral = 0;
    double front = 1;
    double gain = settings.gain;
    if (settings.positional != 0) {
        const auto offset = Vec3(settings.position) - Vec3(listener.position);
        const auto distance = offset.length();
        const auto& curve = settings.attenuation;
        const auto reference = static_cast<double>(curve.reference_distance);
        const auto clamped = std::clamp(distance, reference, static_cast<double>(curve.max_distance));
        gain *= reference / (reference + static_cast<double>(curve.rolloff_factor) * (clamped - reference));
        if (distance > std::numeric_limits<float>::epsilon()) {
            const Vec3 forward(listener.forward);
            const auto right = forward.cross(Vec3(listener.up));
            const auto up = right.cross(forward);
            const auto safe_float_length = std::sqrt(std::numeric_limits<float>::max() / 2.0);
            const auto scale = distance > safe_float_length ? distance : 1.0;
            const auto x = static_cast<float>(offset.dot(right) / (right.length() * scale));
            const auto y = static_cast<float>(offset.dot(up) / (up.length() * scale));
            const Vec3 back(-forward.x, -forward.y, -forward.z);
            const auto z = static_cast<float>(offset.dot(back) / (back.length() * scale));
            // OpenAL Soft projects the rounded vertical direction and uses the signed listener-space azimuth.
            // https://github.com/kcat/openal-soft/blob/1.23.1/alc/alu.cpp#L1089-L1101
            const auto inverse_length = 1.0F / std::sqrt(x * x + y * y + z * z);
            const auto vertical = static_cast<double>(std::clamp(y * inverse_length, -1.0F, 1.0F));
            const auto horizontal = std::sqrt(1.0 - vertical * vertical);
            auto azimuth = std::atan2(static_cast<double>(x), -static_cast<double>(z));
            if (z < 0) {
                constexpr double side = std::numbers::pi / 2;
                azimuth = std::clamp(1.5 * azimuth, -side, side);
            }
            lateral = horizontal * std::sin(azimuth);
            front = horizontal * std::cos(azimuth);
        }
    }
    // Default speaker stereo uses a directional common gain measured against the incumbent loopback.
    constexpr double front_weight = 0.09566212;
    const auto common = 0.5 + front_weight * front;
    return {static_cast<float>(gain * (common - 0.5 * lateral)), static_cast<float>(gain * (common + 0.5 * lateral))};
}

} // namespace

bool valid_listener(const khaoz_audio_listener& listener) noexcept {
    return finite(listener.position) && finite(listener.forward) && finite(listener.up) &&
           Vec3(listener.forward).cross(Vec3(listener.up)).length() > 0;
}

khaoz_status decode_clip(Decoder& decoder, size_t sample_budget, ClipData& clip, khaoz_audio_asset_result& result) {
    clip.channels = decoder.channels();
    clip.sample_rate = decoder.sample_rate();
    std::array<int16_t, mix_block_frames * mix_channels> samples{};
    auto buffer = std::span(samples).first(mix_block_frames * clip.channels);
    for (;;) {
        const auto read = decoder.read(buffer);
        if (read.reason != KHAOZ_AUDIO_DECODE_NONE || (!read.end && read.frames == 0) ||
            read.frames > mix_block_frames) {
            result.decode_reason =
                read.reason == KHAOZ_AUDIO_DECODE_NONE ? KHAOZ_AUDIO_DECODE_MALFORMED_DATA : read.reason;
            return KHAOZ_ERROR_FAULTED;
        }
        const auto count = static_cast<size_t>(read.frames) * clip.channels;
        const auto required = clip.pcm.size() + count;
        if (required > sample_budget) {
            result.reason = KHAOZ_AUDIO_REASON_CLIP_BUDGET;
            return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
        }
        if (required > clip.pcm.capacity()) {
            clip.pcm.reserve(std::min(sample_budget, std::max(required, 2 * clip.pcm.capacity())));
            if (clip.pcm.capacity() > sample_budget) {
                result.reason = KHAOZ_AUDIO_REASON_CLIP_BUDGET;
                return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
            }
        }
        const auto decoded = buffer.first(count);
        clip.pcm.insert(clip.pcm.end(), decoded.begin(), decoded.end());
        if (read.end) {
            break;
        }
    }
    if (clip.pcm.empty()) {
        result.reason = KHAOZ_AUDIO_REASON_EMPTY_ASSET;
        return KHAOZ_ERROR_FAULTED;
    }
    return KHAOZ_OK;
}

VoiceTable::Voice& VoiceTable::pick_one_shot() noexcept {
    const auto idle = std::ranges::find(one_shots_, 0, &Voice::token);
    if (idle != one_shots_.end()) {
        return *idle;
    }
    auto best = steal_cursor_;
    for (size_t offset = 1; offset < one_shots_.size(); ++offset) {
        const auto candidate = (steal_cursor_ + offset) % one_shots_.size();
        if (one_shots_[candidate].settings.priority < one_shots_[best].settings.priority) {
            best = candidate;
        }
    }
    steal_cursor_ = (best + 1) % one_shots_.size();
    return one_shots_[best];
}

bool VoiceTable::detach_allowed(const Voice& voice) const noexcept {
    return can_detach_ == nullptr || can_detach_(voice.token, detach_context_);
}

khaoz_status VoiceTable::insert(ClipData&& clip, khaoz_audio_clip& token) noexcept {
    const auto available = std::ranges::find(clips_, 0, &Clip::token);
    if (available == clips_.end()) {
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
    }
    token = next_mixer_token();
    if (token == 0) {
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
    }
    loaded_samples_ += clip.pcm.capacity();
    *available = {token, std::move(clip)};
    return KHAOZ_OK;
}

khaoz_status VoiceTable::unload(khaoz_audio_clip token, khaoz_audio_reason& reason, ClipData& released) noexcept {
    const auto clip = std::ranges::find(clips_, token, &Clip::token);
    if (token == 0 || clip == clips_.end()) {
        return KHAOZ_ERROR_STALE_HANDLE;
    }
    if (std::ranges::any_of(loops_,
                            [&](const Voice& voice) { return voice.clip == &*clip && !detach_allowed(voice); })) {
        reason = KHAOZ_AUDIO_REASON_DETACH;
        return KHAOZ_ERROR_FAULTED;
    }
    for (auto& voice : loops_) {
        if (voice.clip == &*clip) {
            voice = {};
        }
    }
    for (auto& voice : one_shots_) {
        if (voice.clip == &*clip) {
            voice = {};
        }
    }
    loaded_samples_ -= clip->data.pcm.capacity();
    released = std::move(clip->data);
    *clip = {};
    return KHAOZ_OK;
}

khaoz_status VoiceTable::play(const khaoz_audio_play_desc& desc, bool loop, khaoz_audio_playback& token) noexcept {
    if (!valid_gain(desc.gain) || !std::isfinite(desc.pitch) || desc.positional > 1 ||
        desc.priority > KHAOZ_AUDIO_PRIORITY_HIGH ||
        (desc.positional != 0 && (!finite(desc.position) || !valid_curve(desc.attenuation)))) {
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    }
    const auto clip = std::ranges::find(clips_, desc.clip, &Clip::token);
    if (desc.clip == 0 || clip == clips_.end()) {
        return KHAOZ_ERROR_STALE_HANDLE;
    }
    const auto free_loop = std::ranges::find(loops_, 0, &Voice::token);
    if (loop && free_loop == loops_.end()) {
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
    }
    token = next_mixer_token();
    if (token == 0) {
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
    }
    auto& voice = loop ? *free_loop : pick_one_shot();
    voice = {token, &*clip, 0, desc};
    return KHAOZ_OK;
}

khaoz_status VoiceTable::stop_loop(khaoz_audio_playback token, khaoz_audio_reason& reason) noexcept {
    if (token == 0) {
        return KHAOZ_ERROR_STALE_HANDLE;
    }
    const auto loop = std::ranges::find(loops_, token, &Voice::token);
    if (loop == loops_.end()) {
        return std::ranges::find(one_shots_, token, &Voice::token) == one_shots_.end() ? KHAOZ_ERROR_STALE_HANDLE
                                                                                       : KHAOZ_ERROR_WRONG_KIND;
    }
    if (!detach_allowed(*loop)) {
        reason = KHAOZ_AUDIO_REASON_DETACH;
        return KHAOZ_ERROR_FAULTED;
    }
    *loop = {};
    return KHAOZ_OK;
}

khaoz_status VoiceTable::update(khaoz_audio_playback token, const khaoz_audio_voice_desc& desc,
                                khaoz_audio_reason& reason) noexcept {
    constexpr uint32_t flags = KHAOZ_AUDIO_VOICE_GAIN | KHAOZ_AUDIO_VOICE_POSITION;
    const bool gain = (desc.flags & KHAOZ_AUDIO_VOICE_GAIN) != 0;
    const bool position = (desc.flags & KHAOZ_AUDIO_VOICE_POSITION) != 0;
    if ((desc.flags & ~flags) != 0 || (gain && !valid_gain(desc.gain)) || (position && !finite(desc.position))) {
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    }
    if (token == 0) {
        return KHAOZ_ERROR_STALE_HANDLE;
    }
    const auto loop = std::ranges::find(loops_, token, &Voice::token);
    const auto shot = std::ranges::find(one_shots_, token, &Voice::token);
    auto* voice = loop != loops_.end() ? &*loop : shot != one_shots_.end() ? &*shot : nullptr;
    if (voice == nullptr) {
        return KHAOZ_ERROR_STALE_HANDLE;
    }
    if (position && voice->settings.positional == 0) {
        reason = KHAOZ_AUDIO_REASON_NOT_POSITIONAL;
        return KHAOZ_ERROR_UNSUPPORTED;
    }
    if (gain) {
        voice->settings.gain = desc.gain;
    }
    if (position) {
        voice->settings.position = desc.position;
    }
    return KHAOZ_OK;
}

void VoiceTable::mix_voice(Voice& voice, bool loop, MixBlock& block) const noexcept {
    if (voice.clip == nullptr) {
        return;
    }
    const auto& clip = voice.clip->data;
    const auto frames = clip.pcm.size() / clip.channels;
    const auto gains = voice_gains(clip, voice.settings, listener_);
    const auto step = static_cast<double>(clip.sample_rate) *
                      std::max(0.01, static_cast<double>(voice.settings.pitch)) / KHAOZ_AUDIO_MIX_SAMPLE_RATE;
    for (size_t frame = 0; frame < mix_block_frames; ++frame) {
        const auto base = static_cast<size_t>(voice.cursor);
        const auto next = base + 1 < frames ? base + 1 : loop ? 0 : base;
        const auto fraction = static_cast<float>(voice.cursor - static_cast<double>(base));
        const auto sample =
            interpolate(pcm_frame(clip.pcm, base, clip.channels), pcm_frame(clip.pcm, next, clip.channels), fraction);
        block[frame * mix_channels] += sample.left * gains.left;
        block[frame * mix_channels + 1] += sample.right * gains.right;
        voice.cursor += step;
        if (voice.cursor >= static_cast<double>(frames)) {
            if (!loop) {
                voice = {};
                return;
            }
            voice.cursor = std::fmod(voice.cursor, static_cast<double>(frames));
        }
    }
}

void VoiceTable::render(MixBlock& block) noexcept {
    for (auto& voice : one_shots_) {
        mix_voice(voice, false, block);
    }
    for (auto& voice : loops_) {
        mix_voice(voice, true, block);
    }
}

void VoiceTable::report(khaoz_audio_status& status) const noexcept {
    const auto active = [](const Voice& voice) { return voice.token != 0; };
    status.active_one_shots = static_cast<uint32_t>(std::ranges::count_if(one_shots_, active));
    status.active_loops = static_cast<uint32_t>(std::ranges::count_if(loops_, active));
}

} // namespace khaoz::audio
