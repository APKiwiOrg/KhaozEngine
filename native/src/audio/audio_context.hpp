#pragma once

#include "mixer.hpp"
#include "output_follower.hpp"

namespace khaoz::audio {

struct AudioContext {
    Mixer mixer;
    std::unique_ptr<OutputFollower> output;

    explicit AudioContext(WorkerMode mode, DetachCheck detach = nullptr, void* data = nullptr)
        : mixer(mode, detach, data) {}
};

khaoz_status register_context(std::shared_ptr<AudioContext> context, khaoz_audio_context& handle);
std::shared_ptr<AudioContext> make_default_audio_context();

} // namespace khaoz::audio
