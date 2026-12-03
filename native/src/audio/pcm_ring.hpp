#pragma once

#include "khaoz/khaoz_audio.h"

#include <array>
#include <atomic>
#include <span>

namespace khaoz::audio {

inline constexpr size_t mix_channels = KHAOZ_AUDIO_MIX_CHANNELS;
inline constexpr size_t mix_block_frames = KHAOZ_AUDIO_MIX_BLOCK_FRAMES;
using MixBlock = std::array<float, mix_block_frames * mix_channels>;

class OutputRing {
    static constexpr size_t capacity = 4 * mix_block_frames;
    static_assert(std::atomic<uint64_t>::is_always_lock_free);

    std::array<float, capacity * mix_channels> samples_{};
    std::atomic<uint64_t> written_{0};
    std::atomic<uint64_t> read_{0};
    std::atomic<uint64_t> silence_{0};

  public:
    bool can_push() const noexcept;
    void push(const MixBlock& block) noexcept;
    void consume(std::span<float> output) noexcept;
    void report(khaoz_audio_status& status) const noexcept;
};

} // namespace khaoz::audio
