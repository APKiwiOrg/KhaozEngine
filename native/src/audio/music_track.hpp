#pragma once

#include "mix_samples.hpp"

namespace khaoz::audio {

struct MusicBlock {
    std::array<int16_t, mix_block_frames * mix_channels> samples{};
    ReadResult decoded{};
};

class MusicTrack {
    static constexpr size_t capacity = 4 * mix_block_frames;
    std::array<StereoFrame, capacity> pcm_{};
    size_t first_ = 0;
    size_t count_ = 0;
    uint32_t phase_ = 0;
    uint32_t sample_rate_;
    uint32_t channels_;
    bool finished_ = false;
    bool starved_ = false;
    khaoz_audio_decode_reason_code fault_ = KHAOZ_AUDIO_DECODE_NONE;
    std::unique_ptr<Decoder> decoder_;

  public:
    float gain;
    bool paused = false;

    MusicTrack(std::unique_ptr<Decoder> decoder, float initial_gain,
               std::shared_ptr<const DecodeCancellation> cancellation);

    bool can_decode() const noexcept { return !finished_ && capacity - count_ >= mix_block_frames; }
    MusicBlock read();
    void release_decoder() noexcept { decoder_.reset(); }
    void append(const MusicBlock& block) noexcept;
    size_t render(MixBlock& block) noexcept;
    void report(khaoz_audio_status& status) const noexcept;
};

} // namespace khaoz::audio
