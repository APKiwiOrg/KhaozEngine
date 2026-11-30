#include "output_follower.hpp"

#include <chrono>
#include <utility>

namespace khaoz::audio {

OutputFollower::OutputFollower(std::unique_ptr<OutputDevice> output) : output_(std::move(output)) {}

OutputFollower::~OutputFollower() { close(); }

void OutputFollower::poll() noexcept {
    if (backend_.load(std::memory_order_relaxed) != KHAOZ_AUDIO_DEVICE_UNAVAILABLE) {
        if (!output_->changed()) {
            return;
        }
        backend_.store(KHAOZ_AUDIO_DEVICE_UNAVAILABLE, std::memory_order_relaxed);
        output_->close();
    }
    backend_.store(output_->open(), std::memory_order_relaxed);
}

void OutputFollower::start() {
    std::unique_lock lock(wait_mutex_);
    worker_ = std::thread([this] {
        poll();
        {
            std::unique_lock wait(wait_mutex_);
            initialized_ = true;
            wake_.notify_one();
            while (!wake_.wait_for(wait, std::chrono::milliseconds(500), [this] { return closing_; })) {
                wait.unlock();
                poll();
                wait.lock();
            }
        }
        output_->close();
        backend_.store(KHAOZ_AUDIO_DEVICE_UNAVAILABLE, std::memory_order_relaxed);
    });
    wake_.wait(lock, [this] { return initialized_; });
}

void OutputFollower::close() noexcept {
    {
        const std::lock_guard lock(wait_mutex_);
        if (closing_) {
            return;
        }
        closing_ = true;
    }
    wake_.notify_one();
    if (worker_.joinable()) {
        worker_.join();
    } else {
        output_->close();
        backend_.store(KHAOZ_AUDIO_DEVICE_UNAVAILABLE, std::memory_order_relaxed);
    }
}

void OutputFollower::report(khaoz_audio_status& status) const noexcept {
    const auto backend = backend_.load(std::memory_order_relaxed);
    status.device_backend = backend;
    status.device_available = backend != KHAOZ_AUDIO_DEVICE_UNAVAILABLE ? 1u : 0u;
}

} // namespace khaoz::audio
