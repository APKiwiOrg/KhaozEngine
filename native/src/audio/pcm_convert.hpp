#pragma once

#include <algorithm>
#include <cmath>
#include <cstdint>

namespace khaoz::audio {

inline int16_t to_pcm(float sample) noexcept {
    if (!std::isfinite(sample)) {
        return 0;
    }
    const float pcm = std::nearbyint(sample * 32767.0f);
    return static_cast<int16_t>(std::clamp(pcm, -32768.0f, 32767.0f));
}

} // namespace khaoz::audio
