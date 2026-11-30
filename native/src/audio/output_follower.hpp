#pragma once

#include "khaoz/khaoz_audio.h"

#include <atomic>
#include <condition_variable>
#include <memory>
#include <mutex>
#include <span>
#include <thread>

namespace khaoz::audio {

class Mixer;

class OutputSink {
    Mixer& mixer_;
    std::atomic<bool> active_{false};

  public:
    explicit OutputSink(Mixer& mixer) : mixer_(mixer) {}
    void activate(bool active) noexcept { active_.store(active, std::memory_order_release); }
    void consume(std::span<float> frames) noexcept;
};

class OutputDevice {
  public:
    virtual ~OutputDevice() = default;
    virtual khaoz_audio_device_backend open(OutputSink& sink) noexcept = 0;
    virtual bool changed() noexcept = 0;
    virtual void quiesce() noexcept = 0;
    virtual void close() noexcept = 0;
};

class OutputFollower {
    OutputSink sink_;
    std::unique_ptr<OutputDevice> output_;
    std::atomic<uint64_t> output_status_{KHAOZ_AUDIO_DEVICE_UNAVAILABLE};
    std::mutex wait_mutex_;
    std::condition_variable wake_;
    bool closing_ = false;
    bool initialized_ = false;
    std::thread worker_;

    void close_current() noexcept;

  public:
    OutputFollower(Mixer& mixer, std::unique_ptr<OutputDevice> output);
    ~OutputFollower();
    void poll() noexcept;
    void start();
    void close() noexcept;
    void report(khaoz_audio_status& status) const noexcept;
    khaoz_audio_output_status status() const noexcept;
};

} // namespace khaoz::audio
