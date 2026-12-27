#pragma once

#include "timeline.hpp"

#include <algorithm>
#include <array>
#include <memory>

namespace khaoz::metal {

struct render_receipt {
    uint64_t value{};
    std::shared_ptr<completion_signal> completion;
};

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

struct present_receipt {
    uint64_t sequence{};
    uint64_t drawable_id{};
    render_receipt writer;
    completion_signal buffer_completed;
    std::atomic_uint64_t reported_drawable_id{};
    std::atomic<double> presented_time{};
    std::atomic_bool presented_callback{};

    bool finished() const noexcept { return writer.completion->ready() && buffer_completed.ready(); }
};

class window_retirement {
  public:
    window_retirement() = default;
    window_retirement(const window_retirement&) = delete;
    window_retirement& operator=(const window_retirement&) = delete;

    void prepare(khaoz_gpu_handle owner) {
        // CAMetalLayer keeps a presented drawable until the window server reports it, or until a present that comes
        // more than a second after the last report. That is any number of frames, so only unfinished GPU work counts
        // here.
        const auto live = std::remove_if(items_.begin(), end_, [](const auto& item) { return item->finished(); });
        std::fill(live, end_, nullptr);
        end_ = live;
        if (end_ == items_.end())
            gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_WINDOW_QUEUE_BUSY,
                        "The Metal window has too many presents with unfinished GPU work", owner);
    }

    void publish(const std::shared_ptr<present_receipt>& receipt) noexcept { *end_++ = receipt; }

    std::shared_ptr<drawable_release> hold_drawable() const { return std::make_shared<drawable_release>(held_); }

    const char* wait(dispatch_time_t deadline) const noexcept {
        for (auto it = items_.begin(); it != end_; ++it) {
            if (!(*it)->writer.completion->wait(deadline))
                return "MTLCommandBuffer.renderCompletion";
            if (!(*it)->buffer_completed.wait(deadline))
                return "MTLCommandBuffer.presentCompletion";
        }
        // The AppKit owner may need to process events before Core Animation retires the drawable.
        return held_->empty() ? nullptr : "CAMetalDrawable.retirement";
    }

  private:
    static constexpr size_t capacity = 64;
    std::array<std::shared_ptr<present_receipt>, capacity> items_;
    decltype(items_)::iterator end_ = items_.begin();
    const std::shared_ptr<held_drawables> held_ = std::make_shared<held_drawables>();
};

} // namespace khaoz::metal
