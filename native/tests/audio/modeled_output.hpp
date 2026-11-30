#pragma once

#include "audio/mixer.hpp"
#include "audio/output_follower.hpp"

#include <algorithm>

namespace khaoz::audio::tests {

class ModeledOutput final : public OutputDevice {
    Mixer& mixer_;
    khaoz_audio_device_backend active_ = KHAOZ_AUDIO_DEVICE_UNAVAILABLE;

  public:
    khaoz_audio_device_backend requested = KHAOZ_AUDIO_DEVICE_CORE_AUDIO;
    bool closed_before_open = true;

    explicit ModeledOutput(Mixer& mixer) : mixer_(mixer) {}

    khaoz_audio_device_backend open() noexcept override {
        closed_before_open &= active_ == KHAOZ_AUDIO_DEVICE_UNAVAILABLE;
        active_ = requested;
        return active_;
    }

    bool changed() noexcept override { return requested != active_; }

    void close() noexcept override { active_ = KHAOZ_AUDIO_DEVICE_UNAVAILABLE; }

    void consume(std::span<float> frames) noexcept {
        if (active_ != KHAOZ_AUDIO_DEVICE_UNAVAILABLE) {
            mixer_.consume(frames);
        } else {
            std::ranges::fill(frames, 0.0F);
        }
    }
};

} // namespace khaoz::audio::tests
