#include "recording_retirement.hpp"

namespace khaoz::vulkan {

void recording_retirement::start() {
    if (!worker_.joinable())
        worker_ = std::thread([this] { release_recordings(); });
}

void recording_retirement::enqueue(recordings& pending, recordings::iterator end, uint64_t through) noexcept {
    std::lock_guard lock(mutex_);
    recordings_.splice(recordings_.end(), pending, pending.begin(), end);
    queued_through_ = through;
    ready_.notify_one();
}

void recording_retirement::wait_through(uint64_t cutoff) {
    std::unique_lock lock(mutex_);
    released_.wait(lock, [&] { return released_through_ >= cutoff; });
}

void recording_retirement::finish() noexcept {
    if (!worker_.joinable())
        return;
    {
        std::lock_guard lock(mutex_);
        finishing_ = true;
    }
    ready_.notify_one();
    worker_.join();
}

void recording_retirement::release_recordings() {
    std::unique_lock lock(mutex_);
    for (;;) {
        ready_.wait(lock, [&] { return finishing_ || !recordings_.empty(); });
        if (recordings_.empty())
            return;
        recordings batch;
        batch.splice(batch.end(), recordings_);
        const auto through = queued_through_;
        lock.unlock();
        batch.clear();
        lock.lock();
        released_through_ = through;
        released_.notify_all();
    }
}

} // namespace khaoz::vulkan
