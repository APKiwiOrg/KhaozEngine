#pragma once

#include "decoder.hpp"

#include <variant>

namespace khaoz::audio {

enum class WorkerMode : uint8_t { threaded, manual };
using MusicSource = std::variant<const char*, OpenResult>;
using DetachCheck = bool (*)(khaoz_audio_playback, void*) noexcept;

class Mixer {
    struct State;
    std::unique_ptr<State> state_;

  public:
    explicit Mixer(WorkerMode mode, DetachCheck can_detach = nullptr, void* detach_context = nullptr);
    ~Mixer();
    Mixer(const Mixer&) = delete;
    Mixer& operator=(const Mixer&) = delete;

    void close();
    khaoz_status music_start(MusicSource source, float gain, khaoz_audio_asset_result& result, DecodeWake wake = {});
    khaoz_status music_stop();
    khaoz_status update(const khaoz_audio_update_desc& desc, khaoz_audio_status& status);
    khaoz_status clip_load(OpenResult opened, khaoz_audio_clip_result& result);
    khaoz_status clip_unload(khaoz_audio_clip clip, khaoz_audio_reason& reason);
    khaoz_status play(const khaoz_audio_play_desc& desc, bool loop, khaoz_audio_playback& playback);
    khaoz_status one_shots_stop();
    khaoz_status loop_stop(khaoz_audio_playback playback, khaoz_audio_reason& reason);
    khaoz_status voice_update(khaoz_audio_playback playback, const khaoz_audio_voice_desc& desc,
                              khaoz_audio_reason& reason);

    bool step_mix();
    bool step_decode();
    void consume(std::span<float> interleaved_stereo) noexcept;
};

} // namespace khaoz::audio
