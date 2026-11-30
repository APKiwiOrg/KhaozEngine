#include "output_follower.hpp"

#include "mixer.hpp"

#include <algorithm>
#include <chrono>
#include <utility>

namespace khaoz::audio {

namespace {

constexpr unsigned backend_bits = 8;
constexpr uint64_t backend_mask = (uint64_t{1} << backend_bits) - 1;
static_assert(KHAOZ_AUDIO_DEVICE_ALSA <= backend_mask);

} // namespace

void OutputSink::consume(std::span<float> frames) noexcept {
    if (active_.load(std::memory_order_acquire)) {
        mixer_.consume(frames);
    } else {
        std::ranges::fill(frames, 0.0F);
    }
}

OutputFollower::OutputFollower(Mixer& mixer, std::unique_ptr<OutputDevice> output)
    : sink_(mixer), output_(std::move(output)) {}

OutputFollower::~OutputFollower() { close(); }

void OutputFollower::poll() noexcept {
    const auto previous = status();
    if (previous.backend != KHAOZ_AUDIO_DEVICE_UNAVAILABLE) {
        if (!output_->changed()) {
            return;
        }
        close_current();
    }
    const auto backend = output_->open(sink_);
    if (backend != KHAOZ_AUDIO_DEVICE_UNAVAILABLE) {
        sink_.activate(true);
        output_status_.store(((previous.generation + 1) << backend_bits) | backend, std::memory_order_relaxed);
    }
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
        close_current();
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
        close_current();
    }
}

void OutputFollower::report(khaoz_audio_status& status) const noexcept {
    const auto current = this->status();
    status.device_backend = current.backend;
    status.device_available = current.backend != KHAOZ_AUDIO_DEVICE_UNAVAILABLE ? 1u : 0u;
}

khaoz_audio_output_status OutputFollower::status() const noexcept {
    const auto current = output_status_.load(std::memory_order_relaxed);
    return {current >> backend_bits, static_cast<khaoz_audio_device_backend>(current & backend_mask), 0};
}

void OutputFollower::close_current() noexcept {
    sink_.activate(false);
    const auto current = output_status_.load(std::memory_order_relaxed);
    output_status_.store((current & ~backend_mask) | KHAOZ_AUDIO_DEVICE_UNAVAILABLE, std::memory_order_relaxed);
    output_->quiesce();
    output_->close();
}

} // namespace khaoz::audio
