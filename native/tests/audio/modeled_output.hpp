#pragma once

#include "audio/mixer.hpp"
#include "audio/output_follower.hpp"
#include "audio/playback_routes.hpp"

#include <algorithm>
#include <array>

namespace khaoz::audio::tests {

class ModeledOutput final : public OutputDevice {
    OutputSink* sink_ = nullptr;
    std::optional<std::string_view> opened_alsa_route_;
    unsigned opened_route_epoch_ = 0;
    khaoz_audio_device_backend active_ = KHAOZ_AUDIO_DEVICE_UNAVAILABLE;

  public:
    khaoz_audio_device_backend requested = KHAOZ_AUDIO_DEVICE_CORE_AUDIO;
    bool closed_before_open = true;

    std::optional<std::string_view> alsa_route;
    unsigned route_epoch = 0;
    bool fail_next_start = false;
    std::array<float, 2> rejected_prefill{};

    khaoz_audio_device_backend open(OutputSink& sink) noexcept override {
        sink_ = &sink;
        closed_before_open &= active_ == KHAOZ_AUDIO_DEVICE_UNAVAILABLE;
        if (fail_next_start) {
            fail_next_start = false;
            sink_->consume(rejected_prefill);
            return KHAOZ_AUDIO_DEVICE_UNAVAILABLE;
        }
        active_ = requested;
        opened_alsa_route_ = alsa_route;
        opened_route_epoch_ = route_epoch;
        return active_;
    }

    bool changed() noexcept override {
        return requested != active_ || route_epoch != opened_route_epoch_ ||
               (active_ == KHAOZ_AUDIO_DEVICE_ALSA && alsa_route_changed(opened_alsa_route_, alsa_route));
    }

    const std::optional<std::string_view>& opened_route() const noexcept { return opened_alsa_route_; }

    void quiesce() noexcept override {}

    void close() noexcept override { active_ = KHAOZ_AUDIO_DEVICE_UNAVAILABLE; }

    void consume(std::span<float> frames) noexcept {
        if (active_ != KHAOZ_AUDIO_DEVICE_UNAVAILABLE) {
            sink_->consume(frames);
        } else {
            std::ranges::fill(frames, 0.0F);
        }
    }
};

} // namespace khaoz::audio::tests
