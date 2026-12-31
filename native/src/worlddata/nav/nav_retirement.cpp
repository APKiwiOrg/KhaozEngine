#include "nav_retirement.hpp"

#include <atomic>
#include <condition_variable>
#include <mutex>
#include <thread>
#include <utility>

namespace khaoz::worlddata::nav {
namespace {

class retirement_queue;
constinit std::atomic<retirement_queue*> active{nullptr};

class retirement_queue {
  public:
    retirement_queue() : worker_([this] { collect(); }) { active.store(this, std::memory_order_release); }

    ~retirement_queue() {
        active.store(nullptr, std::memory_order_release);
        {
            const std::scoped_lock lock(mutex_);
            stopping_ = true;
        }
        ready_.notify_one();
        worker_.join();
    }

    void put(retired_nav* object) noexcept {
        {
            const std::scoped_lock lock(mutex_);
            object->next = first_;
            first_ = object;
        }
        ready_.notify_one();
    }

  private:
    void collect() noexcept {
        std::unique_lock lock(mutex_);
        for (;;) {
            ready_.wait(lock, [this] { return first_ || stopping_; });
            auto* list = std::exchange(first_, nullptr);
            if (!list)
                return;
            lock.unlock();
            while (list) {
                auto* object = list;
                list = object->next;
                object->destroy(object);
            }
            lock.lock();
        }
    }

    std::mutex mutex_;
    std::condition_variable ready_;
    retired_nav* first_{};
    bool stopping_{};
    std::thread worker_;
};

} // namespace

void enable_nav_retirement() { static retirement_queue queue; }

void retire_nav_object(retired_nav* object) noexcept {
    if (auto* queue = active.load(std::memory_order_acquire))
        queue->put(object);
    else
        object->destroy(object);
}

} // namespace khaoz::worlddata::nav
