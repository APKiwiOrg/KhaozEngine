#pragma once

#include "khaoz/khaoz_audio.h"

#include <atomic>
#include <condition_variable>
#include <memory>
#include <mutex>
#include <thread>

namespace khaoz::audio {

class OutputDevice {
  public:
    virtual ~OutputDevice() = default;
    virtual khaoz_audio_device_backend open() noexcept = 0;
    virtual bool changed() noexcept = 0;
    virtual void close() noexcept = 0;
};

class OutputFollower {
    std::unique_ptr<OutputDevice> output_;
    std::atomic<khaoz_audio_device_backend> backend_{KHAOZ_AUDIO_DEVICE_UNAVAILABLE};
    std::mutex wait_mutex_;
    std::condition_variable wake_;
    bool closing_ = false;
    bool initialized_ = false;
    std::thread worker_;

  public:
    explicit OutputFollower(std::unique_ptr<OutputDevice> output);
    ~OutputFollower();
    void poll() noexcept;
    void start();
    void close() noexcept;
    void report(khaoz_audio_status& status) const noexcept;
};

} // namespace khaoz::audio
