#pragma once

#include <atomic>
#include <dispatch/dispatch.h>

namespace khaoz::metal {

class test_checkpoint {
  public:
    void signal() const noexcept { notify<false>(); }
    void pause() const noexcept { notify<true>(); }

  private:
    friend class completion_checkpoint_test_gate;

    struct observation {
        dispatch_semaphore_t entered;
        dispatch_semaphore_t resume;
    };

    template <bool Pause> void notify() const noexcept {
        // An inactive checkpoint costs one relaxed load and branch.
        if (observer_.load(std::memory_order_relaxed) != nullptr) {
            if (const auto* observer = observer_.exchange(nullptr)) {
                dispatch_semaphore_signal(observer->entered);
                if constexpr (Pause)
                    dispatch_semaphore_wait(observer->resume, DISPATCH_TIME_FOREVER);
            }
        }
    }

    mutable std::atomic<const observation*> observer_{};
};

struct completion_test_checkpoints {
    test_checkpoint denied_fence_poll;
    test_checkpoint before_publication;
    test_checkpoint after_publication;
    test_checkpoint waiting_for_publication;
    test_checkpoint before_drawable_host;
    test_checkpoint buffer_map_reserved;
    test_checkpoint buffer_write_reserved;
    test_checkpoint buffer_read_reserved;
};

struct timestamp_test_checkpoints {
    test_checkpoint descriptor_requested;
    test_checkpoint clock_sampled;
    test_checkpoint counter_read;
};

} // namespace khaoz::metal
