#pragma once

#include "mixer.hpp"
#include "pcm_ring.hpp"

#include <array>
#include <vector>

namespace khaoz::audio {

struct ClipData {
    std::vector<int16_t> pcm;
    uint32_t channels = 0;
    uint32_t sample_rate = 0;
};

khaoz_status decode_clip(Decoder& decoder, size_t sample_budget, ClipData& clip, khaoz_audio_asset_result& result);

class VoiceTable {
    struct Clip {
        khaoz_audio_clip token = 0;
        ClipData data;
    };

    struct Voice {
        khaoz_audio_playback token = 0;
        const Clip* clip = nullptr;
        double cursor = 0;
        khaoz_audio_play_desc settings{};
    };

    static constexpr size_t max_clips = 256;
    static constexpr size_t max_samples = size_t{32} * 1024 * 1024 / sizeof(int16_t);
    std::array<Clip, max_clips> clips_{};
    std::array<Voice, KHAOZ_AUDIO_ONE_SHOT_CAPACITY> one_shots_{};
    std::array<Voice, KHAOZ_AUDIO_LOOP_CAPACITY> loops_{};
    size_t steal_cursor_ = 0;
    size_t loaded_samples_ = 0;
    khaoz_audio_listener listener_{{}, {0, 0, -1}, {0, 1, 0}};
    DetachCheck can_detach_;
    void* detach_context_;

    Voice& pick_one_shot() noexcept;
    bool detach_allowed(const Voice& voice) const noexcept;
    void mix_voice(Voice& voice, bool loop, MixBlock& block) const noexcept;

  public:
    VoiceTable(DetachCheck can_detach, void* detach_context)
        : can_detach_(can_detach), detach_context_(detach_context) {}

    size_t sample_budget() const noexcept { return max_samples - loaded_samples_; }
    khaoz_status insert(ClipData&& clip, khaoz_audio_clip& token) noexcept;
    khaoz_status unload(khaoz_audio_clip token, khaoz_audio_reason& reason, ClipData& released) noexcept;
    khaoz_status play(const khaoz_audio_play_desc& desc, bool loop, khaoz_audio_playback& token) noexcept;
    void stop_one_shots() noexcept { one_shots_.fill({}); }
    khaoz_status stop_loop(khaoz_audio_playback token, khaoz_audio_reason& reason) noexcept;
    khaoz_status update(khaoz_audio_playback token, const khaoz_audio_voice_desc& desc,
                        khaoz_audio_reason& reason) noexcept;
    void set_listener(const khaoz_audio_listener& listener) noexcept { listener_ = listener; }
    void render(MixBlock& block) noexcept;
    void report(khaoz_audio_status& status) const noexcept;
};

bool valid_listener(const khaoz_audio_listener& listener) noexcept;

} // namespace khaoz::audio
