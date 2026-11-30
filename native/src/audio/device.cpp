#include "alsa_route_probe.hpp"
#include "audio_context.hpp"
#include "playback_routes.hpp"

#include <miniaudio.h>

#include <array>
#include <optional>
#include <string>
#include <string_view>
#include <utility>

namespace khaoz::audio {
namespace {

struct Backend {
    ma_backend driver;
    khaoz_audio_device_backend reported;
};

constexpr std::array backends{
    Backend{ma_backend_wasapi, KHAOZ_AUDIO_DEVICE_WASAPI},
    Backend{ma_backend_coreaudio, KHAOZ_AUDIO_DEVICE_CORE_AUDIO},
    Backend{ma_backend_pulseaudio, KHAOZ_AUDIO_DEVICE_PULSE_AUDIO},
    Backend{ma_backend_alsa, KHAOZ_AUDIO_DEVICE_ALSA},
};

std::optional<ma_device_id> default_playback(ma_context& context) noexcept {
    std::optional<ma_device_id> id;
    const auto result = ma_context_enumerate_devices(
        &context,
        [](ma_context*, ma_device_type type, const ma_device_info* info, void* destination) -> ma_bool32 {
            return continue_playback_search(type == ma_device_type_playback, info->isDefault != MA_FALSE, info->id,
                                            *static_cast<std::optional<ma_device_id>*>(destination))
                       ? MA_TRUE
                       : MA_FALSE;
        },
        &id);
    return result == MA_SUCCESS ? id : std::nullopt;
}

class DesktopOutput final : public OutputDevice {
    OutputSink* sink_ = nullptr;
    ma_context context_{};
    ma_device device_;
    std::optional<ma_device_id> endpoint_;
    std::string alsa_route_{};
    bool alsa_route_known_ = false;
    std::atomic<bool> interrupted_{false};
    bool context_open_ = false;
    bool device_open_ = false;

    static void render(ma_device* device, void* output, const void*, ma_uint32 frames) noexcept {
        auto& current = *static_cast<DesktopOutput*>(device->pUserData);
        current.sink_->consume({static_cast<float*>(output), static_cast<size_t>(frames) * KHAOZ_AUDIO_MIX_CHANNELS});
    }

    static void notify(const ma_device_notification* event) noexcept {
        if (event->type == ma_device_notification_type_stopped || event->type == ma_device_notification_type_rerouted) {
            auto& current = *static_cast<DesktopOutput*>(event->pDevice->pUserData);
            current.interrupted_.store(true, std::memory_order_release);
        }
    }

    bool open_backend(ma_backend backend) noexcept {
        context_open_ = ma_context_init(&backend, 1, nullptr, &context_) == MA_SUCCESS;
        if (!context_open_) {
            return false;
        }

        if (backend == ma_backend_alsa) {
            if (auto route = read_alsa_route(context_)) {
                alsa_route_ = std::move(*route);
                alsa_route_known_ = true;
            }
        } else {
            endpoint_ = default_playback(context_);
            if (!endpoint_) {
                return false;
            }
        }
        auto config = ma_device_config_init(ma_device_type_playback);
        config.playback.pDeviceID = endpoint_ ? &*endpoint_ : nullptr;
        config.playback.format = ma_format_f32;
        config.playback.channels = KHAOZ_AUDIO_MIX_CHANNELS;
        config.sampleRate = KHAOZ_AUDIO_MIX_SAMPLE_RATE;
        config.periodSizeInFrames = KHAOZ_AUDIO_MIX_BLOCK_FRAMES;
        config.wasapi.noAutoStreamRouting = MA_TRUE;
        config.dataCallback = render;
        config.notificationCallback = notify;
        config.pUserData = this;
        interrupted_.store(false, std::memory_order_relaxed);
        device_open_ = ma_device_init(&context_, &config, &device_) == MA_SUCCESS;
        return device_open_ && ma_device_start(&device_) == MA_SUCCESS;
    }

  public:
    ~DesktopOutput() override {
        quiesce();
        close();
    }

    khaoz_audio_device_backend open(OutputSink& sink) noexcept override {
        sink_ = &sink;
        for (const auto& backend : backends) {
            if (open_backend(backend.driver)) {
                return backend.reported;
            }
            quiesce();
            close();
        }
        return KHAOZ_AUDIO_DEVICE_UNAVAILABLE;
    }

    bool changed() noexcept override {
        if (interrupted_.load(std::memory_order_acquire) || ma_device_get_state(&device_) != ma_device_state_started) {
            return true;
        }
        if (context_.backend == ma_backend_alsa) {
            const auto opened = alsa_route_known_ ? std::optional<std::string_view>{alsa_route_} : std::nullopt;
            return alsa_route_changed(opened, read_alsa_route(context_));
        }
        const auto latest = default_playback(context_);
        return !latest || !endpoint_ || ma_device_id_equal(&*latest, &*endpoint_) == MA_FALSE;
    }

    void quiesce() noexcept override {
        // In this pin, only synchronous backends supply a wake callback. Stop calls it before the worker joins.
        if (device_open_ && context_.callbacks.onDeviceDataLoopWakeup != nullptr) {
            ma_device_stop(&device_);
        }
    }

    void close() noexcept override {
        if (device_open_) {
            ma_device_uninit(&device_);
            device_open_ = false;
        }
        if (context_open_) {
            ma_context_uninit(&context_);
            context_open_ = false;
        }
        endpoint_.reset();
        alsa_route_.clear();
        alsa_route_known_ = false;
    }
};

} // namespace

std::shared_ptr<AudioContext> make_default_audio_context() {
    auto context = std::make_shared<AudioContext>(WorkerMode::threaded);
    context->output = std::make_unique<OutputFollower>(context->mixer, std::make_unique<DesktopOutput>());
    context->output->start();
    return context;
}

} // namespace khaoz::audio
