#pragma once

#include "khaoz/khaoz_gpu.h"

#include <atomic>
#include <memory>
#include <mutex>

namespace MTL {
class CommandQueue;
}

namespace khaoz::metal {

class window_trace {
    struct unsubmitted_buffer {};

  public:
    using buffer_ticket = std::shared_ptr<const unsubmitted_buffer>;

    bool active() const noexcept { return active_; }
    bool holds_submission() const noexcept { return holds_submission_.load(); }
    void note_submission() noexcept { holds_submission_.store(true); }
    buffer_ticket admit_buffer(khaoz_gpu_handle owner);
    void start_if_ready(MTL::CommandQueue&, const khaoz_gpu_trace_arm_desc&);
    void stop() noexcept;

  private:
    void start(MTL::CommandQueue&, const char* path) noexcept;

    std::mutex admission_;
    const buffer_ticket unsubmitted_ = std::make_shared<unsubmitted_buffer>();
    bool starting_{};
    bool active_{};
    std::atomic_bool holds_submission_{};
};

} // namespace khaoz::metal
