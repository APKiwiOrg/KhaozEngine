#include <doctest/doctest.h>

#include "audio/audio_context.hpp"

#include <atomic>
#include <condition_variable>
#include <mutex>
#include <thread>

namespace {

using namespace khaoz::audio;

class BlockingOutput final : public OutputDevice {
    std::mutex mutex_;
    std::condition_variable wake_;
    unsigned opened_ = 0;
    bool release_ = false;
    bool exited_ = true;
    std::thread callback_;

  public:
    std::atomic<bool> replace{false};
    bool quiesced_before_close = true;

    khaoz_audio_device_backend open(OutputSink&) noexcept override {
        const std::lock_guard lock(mutex_);
        exited_ = false;
        release_ = false;
        callback_ = std::thread([this] {
            std::unique_lock lock(mutex_);
            ++opened_;
            wake_.notify_all();
            wake_.wait(lock, [this] { return release_; });
            exited_ = true;
        });
        return KHAOZ_AUDIO_DEVICE_PULSE_AUDIO;
    }

    bool changed() noexcept override { return replace.exchange(false); }

    void quiesce() noexcept override {
        if (callback_.joinable()) {
            {
                const std::lock_guard lock(mutex_);
                release_ = true;
            }
            wake_.notify_all();
            callback_.join();
        }
    }

    void close() noexcept override {
        {
            const std::lock_guard lock(mutex_);
            quiesced_before_close &= exited_;
        }
        quiesce();
    }

    bool callback_exited() {
        const std::lock_guard lock(mutex_);
        return exited_;
    }

    void wait_for_callback(unsigned opening) {
        std::unique_lock lock(mutex_);
        wake_.wait(lock, [&] { return opened_ >= opening; });
    }
};

TEST_CASE("The follower worker wakes and joins a blocked callback before reopen and destroy" *
          doctest::test_suite("audio-output-worker")) {
    auto context = std::make_shared<AudioContext>(WorkerMode::manual);
    auto output = std::make_unique<BlockingOutput>();
    auto& device = *output;
    context->output = std::make_unique<OutputFollower>(context->mixer, std::move(output));
    khaoz_audio_context handle{};
    REQUIRE(register_context(context, handle) == KHAOZ_OK);
    context->output->start();
    device.wait_for_callback(1);
    device.replace.store(true);
    device.wait_for_callback(2);
    CHECK(device.quiesced_before_close);
    REQUIRE_FALSE(device.callback_exited());
    REQUIRE(khaoz_audio_destroy(handle) == KHAOZ_OK);
    CHECK(device.callback_exited());
    CHECK(device.quiesced_before_close);
}

} // namespace
