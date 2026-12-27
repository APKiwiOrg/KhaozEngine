#pragma once

#include <atomic>
#include <memory>
#include <utility>

namespace khaoz::metal {

/// The presented drawables Core Animation has not released yet, shared with each of them.
class held_drawables {
  public:
    bool empty() const noexcept { return count_.load() == 0; }

  private:
    friend class drawable_release;
    std::atomic_uint64_t count_{};
};

/// One presented drawable, reported as released by whichever callback comes first.
class drawable_release {
  public:
    explicit drawable_release(std::shared_ptr<held_drawables> held) noexcept : held_(std::move(held)) {
        held_->count_.fetch_add(1);
    }
    ~drawable_release() { report(); }
    drawable_release(const drawable_release&) = delete;
    drawable_release& operator=(const drawable_release&) = delete;

    void report() noexcept {
        if (!reported_.exchange(true))
            held_->count_.fetch_sub(1);
    }

  private:
    const std::shared_ptr<held_drawables> held_;
    std::atomic_bool reported_{};
};

} // namespace khaoz::metal
