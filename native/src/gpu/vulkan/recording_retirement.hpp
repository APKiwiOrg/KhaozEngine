#pragma once

#include <condition_variable>
#include <cstdint>
#include <list>
#include <memory>
#include <mutex>
#include <thread>

namespace khaoz::vulkan {

class recording;

class recording_retirement {
  public:
    using recordings = std::list<std::shared_ptr<recording>>;

    void start();
    void enqueue(recordings& pending, recordings::iterator end, uint64_t through) noexcept;
    void wait_through(uint64_t cutoff);
    void finish() noexcept;

  private:
    void release_recordings();

    std::mutex mutex_;
    std::condition_variable ready_;
    std::condition_variable released_;
    recordings recordings_;
    uint64_t queued_through_{};
    uint64_t released_through_{};
    bool finishing_{};
    std::thread worker_;
};

} // namespace khaoz::vulkan
