#include "mixer.hpp"

#include "mix_samples.hpp"
#include "music_track.hpp"
#include "voice_table.hpp"

#include <chrono>
#include <condition_variable>
#include <mutex>
#include <thread>
#include <utility>

namespace khaoz::audio {
namespace {

khaoz_status inspect_asset(const OpenResult& asset, khaoz_audio_asset_result& result) noexcept {
    result.decode_reason = asset.reason;
    if (!asset.decoder) {
        return asset.reason == KHAOZ_AUDIO_DECODE_UNSUPPORTED_FORMAT ? KHAOZ_ERROR_UNSUPPORTED : KHAOZ_ERROR_FAULTED;
    }
    if (!mix_format_supported(*asset.decoder)) {
        result.decode_reason = KHAOZ_AUDIO_DECODE_UNSUPPORTED_FORMAT;
        return KHAOZ_ERROR_UNSUPPORTED;
    }
    return KHAOZ_OK;
}

} // namespace

struct Mixer::State {
    const WorkerMode mode;
    std::mutex mutex;
    std::mutex clip_loading;
    std::condition_variable mixer_wake;
    std::condition_variable decoder_wake;
    bool closed = false;
    VoiceTable voices;
    std::shared_ptr<DecodeCancellation> music_request;
    std::shared_ptr<MusicTrack> music;
    OutputRing output;
    MixBlock block{};
    uint64_t music_underrun = 0;
    std::thread mixer;
    std::thread decoder;

    State(WorkerMode worker_mode, DetachCheck can_detach, void* context)
        : mode(worker_mode), voices(can_detach, context) {}

    ~State() { shutdown(); }

    void start() {
        if (mode == WorkerMode::threaded) {
            mixer = std::thread([this] { mix_loop(); });
            decoder = std::thread([this] { decode_loop(); });
        }
    }

    std::shared_ptr<MusicTrack> retire_music_locked() noexcept {
        if (music_request) {
            music_request->request();
            music_request.reset();
        }
        return std::move(music);
    }

    void shutdown() {
        std::shared_ptr<MusicTrack> released;
        {
            const std::lock_guard lock(mutex);
            if (closed) {
                return;
            }
            closed = true;
            released = retire_music_locked();
        }
        mixer_wake.notify_one();
        decoder_wake.notify_one();
        if (mixer.joinable()) {
            mixer.join();
        }
        if (decoder.joinable()) {
            decoder.join();
        }
    }

    bool mix_locked() noexcept {
        if (closed || !output.can_push()) {
            return false;
        }
        block.fill(0.0F);
        if (music) {
            music_underrun += music->render(block);
            if (music->can_decode()) {
                decoder_wake.notify_one();
            }
        }
        voices.render(block);
        for (auto& sample : block) {
            sample = std::clamp(sample, -1.0F, 1.0F);
        }
        output.push(block);
        return true;
    }

    bool decode_ready_locked() const noexcept { return music && music->can_decode(); }

    bool decode_once() {
        std::shared_ptr<MusicTrack> target;
        {
            const std::lock_guard lock(mutex);
            if (closed || !decode_ready_locked()) {
                return false;
            }
            target = music;
        }

        MusicBlock decoded;
        try {
            decoded = target->read();
        } catch (...) {
            decoded.decoded.reason = KHAOZ_AUDIO_DECODE_INTERNAL;
            target->release_decoder();
        }

        const std::lock_guard lock(mutex);
        if (music == target) {
            target->append(decoded);
        }
        return true;
    }

    void mix_loop() {
        for (;;) {
            std::unique_lock lock(mutex);
            if (closed) {
                return;
            }
            if (!mix_locked()) {
                // The sink only copies PCM and updates counters, so the worker checks for freed space.
                mixer_wake.wait_for(lock, std::chrono::milliseconds(3), [this] { return closed; });
            }
        }
    }

    void decode_loop() {
        for (;;) {
            {
                std::unique_lock lock(mutex);
                decoder_wake.wait(lock, [this] { return closed || decode_ready_locked(); });
                if (closed) {
                    return;
                }
            }
            decode_once();
        }
    }
};

Mixer::Mixer(WorkerMode mode, DetachCheck can_detach, void* detach_context)
    : state_(std::make_unique<State>(mode, can_detach, detach_context)) {
    state_->start();
}

Mixer::~Mixer() = default;

void Mixer::close() { state_->shutdown(); }

khaoz_status Mixer::music_start(MusicSource source, float gain, khaoz_audio_asset_result& result, DecodeWake wake) {
    result = {};
    if (!valid_gain(gain)) {
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    }
    const auto request = std::make_shared<DecodeCancellation>(wake);
    std::shared_ptr<MusicTrack> released;
    {
        const std::lock_guard lock(state_->mutex);
        if (state_->closed) {
            return KHAOZ_ERROR_STALE_HANDLE;
        }
        released = state_->retire_music_locked();
        state_->music_request = request;
    }
    released.reset();

    const auto* path = std::get_if<const char*>(&source);
    auto opened = path == nullptr ? std::get<OpenResult>(std::move(source)) : open_decoder(*path);
    const auto inspected = inspect_asset(opened, result);
    if (inspected != KHAOZ_OK) {
        return inspected;
    }
    auto candidate = std::make_shared<MusicTrack>(std::move(opened.decoder), gain, request);
    const auto prime = candidate->read();
    const std::lock_guard lock(state_->mutex);
    if (state_->closed) {
        return KHAOZ_ERROR_STALE_HANDLE;
    }
    if (decode_cancelled(request.get())) {
        result.reason = KHAOZ_AUDIO_REASON_SUPERSEDED;
        return KHAOZ_ERROR_FAULTED;
    }
    if (prime.decoded.reason != KHAOZ_AUDIO_DECODE_NONE) {
        result.decode_reason = prime.decoded.reason;
        return KHAOZ_ERROR_FAULTED;
    }
    if (prime.decoded.frames == 0) {
        result.reason = KHAOZ_AUDIO_REASON_EMPTY_ASSET;
        return KHAOZ_ERROR_FAULTED;
    }
    candidate->append(prime);
    state_->music = std::move(candidate);
    state_->decoder_wake.notify_one();
    return KHAOZ_OK;
}

khaoz_status Mixer::music_stop() {
    std::shared_ptr<MusicTrack> released;
    const std::lock_guard lock(state_->mutex);
    if (state_->closed) {
        return KHAOZ_ERROR_STALE_HANDLE;
    }
    released = state_->retire_music_locked();
    return KHAOZ_OK;
}

khaoz_status Mixer::update(const khaoz_audio_update_desc& desc, khaoz_audio_status& status) {
    status = {};
    constexpr uint32_t flags = static_cast<uint32_t>(KHAOZ_AUDIO_UPDATE_MUSIC_GAIN) | KHAOZ_AUDIO_UPDATE_MUSIC_PAUSE |
                               KHAOZ_AUDIO_UPDATE_LISTENER;
    const bool gain = (desc.flags & KHAOZ_AUDIO_UPDATE_MUSIC_GAIN) != 0;
    const bool pause = (desc.flags & KHAOZ_AUDIO_UPDATE_MUSIC_PAUSE) != 0;
    const bool listener = (desc.flags & KHAOZ_AUDIO_UPDATE_LISTENER) != 0;
    if ((desc.flags & ~flags) != 0 || (gain && !valid_gain(desc.music_gain)) || (pause && desc.music_paused > 1) ||
        (listener && !valid_listener(desc.listener))) {
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    }

    const std::lock_guard lock(state_->mutex);
    if (state_->closed) {
        return KHAOZ_ERROR_STALE_HANDLE;
    }
    if (listener) {
        state_->voices.set_listener(desc.listener);
    }
    if (auto& music = state_->music; music) {
        if (gain) {
            music->gain = desc.music_gain;
        }
        if (pause) {
            music->paused = desc.music_paused != 0;
        }
        music->report(status);
    }
    state_->voices.report(status);
    state_->output.report(status);
    status.music_underrun_frames = state_->music_underrun;
    return KHAOZ_OK;
}

khaoz_status Mixer::clip_load(OpenResult opened, khaoz_audio_clip_result& result) {
    result = {};
    const auto inspected = inspect_asset(opened, result.asset);
    if (inspected != KHAOZ_OK) {
        return inspected;
    }

    const std::lock_guard loading(state_->clip_loading);
    size_t budget = 0;
    {
        const std::lock_guard lock(state_->mutex);
        if (state_->closed) {
            return KHAOZ_ERROR_STALE_HANDLE;
        }
        budget = state_->voices.sample_budget();
    }
    ClipData clip;
    const auto decoded = decode_clip(*opened.decoder, budget, clip, result.asset);
    if (decoded != KHAOZ_OK) {
        return decoded;
    }

    const std::lock_guard lock(state_->mutex);
    return state_->closed ? KHAOZ_ERROR_STALE_HANDLE : state_->voices.insert(std::move(clip), result.clip);
}

khaoz_status Mixer::clip_unload(khaoz_audio_clip clip, khaoz_audio_reason& reason) {
    reason = KHAOZ_AUDIO_REASON_NONE;
    ClipData released;
    const std::lock_guard lock(state_->mutex);
    return state_->closed ? KHAOZ_ERROR_STALE_HANDLE : state_->voices.unload(clip, reason, released);
}

khaoz_status Mixer::play(const khaoz_audio_play_desc& desc, bool loop, khaoz_audio_playback& playback) {
    playback = 0;
    const std::lock_guard lock(state_->mutex);
    return state_->closed ? KHAOZ_ERROR_STALE_HANDLE : state_->voices.play(desc, loop, playback);
}

khaoz_status Mixer::one_shots_stop() {
    const std::lock_guard lock(state_->mutex);
    if (state_->closed) {
        return KHAOZ_ERROR_STALE_HANDLE;
    }
    state_->voices.stop_one_shots();
    return KHAOZ_OK;
}

khaoz_status Mixer::loop_stop(khaoz_audio_playback playback, khaoz_audio_reason& reason) {
    reason = KHAOZ_AUDIO_REASON_NONE;
    const std::lock_guard lock(state_->mutex);
    return state_->closed ? KHAOZ_ERROR_STALE_HANDLE : state_->voices.stop_loop(playback, reason);
}

khaoz_status Mixer::voice_update(khaoz_audio_playback playback, const khaoz_audio_voice_desc& desc,
                                 khaoz_audio_reason& reason) {
    reason = KHAOZ_AUDIO_REASON_NONE;
    const std::lock_guard lock(state_->mutex);
    return state_->closed ? KHAOZ_ERROR_STALE_HANDLE : state_->voices.update(playback, desc, reason);
}

bool Mixer::step_mix() {
    const std::lock_guard lock(state_->mutex);
    return state_->mode == WorkerMode::manual && state_->mix_locked();
}

bool Mixer::step_decode() { return state_->mode == WorkerMode::manual && state_->decode_once(); }

void Mixer::consume(std::span<float> interleaved_stereo) noexcept { state_->output.consume(interleaved_stereo); }

} // namespace khaoz::audio
