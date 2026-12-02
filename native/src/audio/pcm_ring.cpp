#include "pcm_ring.hpp"

#include <algorithm>
#include <cstring>

namespace khaoz::audio {

bool OutputRing::can_push() const noexcept {
    return written_.load(std::memory_order_relaxed) - read_.load(std::memory_order_acquire) <=
           capacity - mix_block_frames;
}

void OutputRing::push(const MixBlock& block) noexcept {
    const auto written = written_.load(std::memory_order_relaxed);
    const auto offset = static_cast<size_t>(written % capacity) * mix_channels;
    std::memcpy(samples_.data() + offset, block.data(), block.size() * sizeof(float));
    written_.store(written + mix_block_frames, std::memory_order_release);
}

void OutputRing::consume(std::span<float> output) noexcept {
    const auto read = read_.load(std::memory_order_relaxed);
    const auto available = written_.load(std::memory_order_acquire) - read;
    const auto requested = output.size() / mix_channels;
    const auto count = std::min(requested, static_cast<size_t>(available));
    const auto offset = static_cast<size_t>(read % capacity);
    const auto first = std::min(count, capacity - offset) * mix_channels;
    const auto copied = count * mix_channels;
    if (first != 0) {
        std::memcpy(output.data(), samples_.data() + offset * mix_channels, first * sizeof(float));
    }
    if (copied > first) {
        std::memcpy(output.data() + first, samples_.data(), (copied - first) * sizeof(float));
    }
    std::ranges::fill(output.subspan(copied), 0.0F);
    read_.store(read + count, std::memory_order_release);
    silence_.fetch_add(requested - count, std::memory_order_relaxed);
}

void OutputRing::report(khaoz_audio_status& status) const noexcept {
    status.frames_mixed = written_.load(std::memory_order_relaxed);
    status.sink_frames = read_.load(std::memory_order_relaxed);
    status.sink_silence_frames = silence_.load(std::memory_order_relaxed);
}

} // namespace khaoz::audio
