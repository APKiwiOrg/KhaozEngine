#pragma once

#include "decoder.hpp"
#include "pcm_ring.hpp"

#include <algorithm>
#include <cmath>

namespace khaoz::audio {

struct StereoFrame {
    float left = 0;
    float right = 0;
};

inline StereoFrame pcm_frame(std::span<const int16_t> samples, size_t frame, size_t channels) noexcept {
    constexpr float scale = 1.0F / 32768.0F;
    const auto offset = frame * channels;
    return {static_cast<float>(samples[offset]) * scale, static_cast<float>(samples[offset + channels - 1]) * scale};
}

inline StereoFrame interpolate(StereoFrame from, StereoFrame to, float fraction) noexcept {
    return {std::lerp(from.left, to.left, fraction), std::lerp(from.right, to.right, fraction)};
}

inline bool mix_format_supported(const Decoder& decoder) noexcept {
    return decoder.channels() >= 1 && decoder.channels() <= mix_channels && decoder.sample_rate() >= 1 &&
           decoder.sample_rate() <= 384000;
}

inline bool valid_gain(float gain) noexcept { return std::isfinite(gain) && gain >= 0.0F && gain <= 1.0F; }

} // namespace khaoz::audio
