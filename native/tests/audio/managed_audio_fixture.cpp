#include "audio/audio_context.hpp"
#include "modeled_output.hpp"

#include <cstdlib>

namespace {

struct Fixture {
    std::weak_ptr<khaoz::audio::AudioContext> context;
    khaoz::audio::tests::ModeledOutput* output = nullptr;
    bool detach_allowed = true;
};

Fixture fixture;

bool can_detach(khaoz_audio_playback, void*) noexcept { return fixture.detach_allowed; }

bool no_device_requested() noexcept {
#ifdef _MSC_VER
    size_t length = 0;
    return getenv_s(&length, nullptr, 0, "KE_AUDIO_FIXTURE_NO_DEVICE") == 0 && length != 0;
#else
    return std::getenv("KE_AUDIO_FIXTURE_NO_DEVICE") != nullptr;
#endif
}

} // namespace

std::shared_ptr<khaoz::audio::AudioContext> khaoz::audio::make_default_audio_context() {
    auto context = std::make_shared<AudioContext>(WorkerMode::manual, can_detach);
    auto output = std::make_unique<tests::ModeledOutput>();
#if defined(_WIN32)
    output->requested = KHAOZ_AUDIO_DEVICE_WASAPI;
#elif defined(__linux__)
    output->requested = KHAOZ_AUDIO_DEVICE_PULSE_AUDIO;
#endif
    if (no_device_requested()) {
        output->requested = KHAOZ_AUDIO_DEVICE_UNAVAILABLE;
    }
    fixture.output = output.get();
    fixture.context = context;
    context->output = std::make_unique<OutputFollower>(context->mixer, std::move(output));
    context->output->poll();
    return context;
}

extern "C" KHAOZ_API uint32_t KHAOZ_CALL khaoz_audio_fixture_step(float* samples, uint32_t frames) {
    if (const auto context = fixture.context.lock();
        context && samples != nullptr && frames <= KHAOZ_AUDIO_MIX_BLOCK_FRAMES) {
        context->mixer.step_decode();
        const auto mixed = context->mixer.step_mix();
        fixture.output->consume({samples, static_cast<size_t>(frames) * KHAOZ_AUDIO_MIX_CHANNELS});
        return mixed ? 1u : 0u;
    }
    return 0;
}

extern "C" KHAOZ_API void KHAOZ_CALL khaoz_audio_fixture_output(khaoz_audio_device_backend backend) {
    if (const auto context = fixture.context.lock()) {
        if (backend == fixture.output->requested)
            ++fixture.output->route_epoch;
        fixture.output->requested = backend;
        context->output->poll();
    }
}

extern "C" KHAOZ_API void KHAOZ_CALL khaoz_audio_fixture_detach(uint32_t allow) { fixture.detach_allowed = allow != 0; }
