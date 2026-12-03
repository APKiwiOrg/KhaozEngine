#pragma once

#include "gpu/device_open.hpp"

#include <array>
#include <atomic>
#include <bit>
#include <cstdint>
#include <mutex>

namespace khaoz::vulkan {

class uniform_frames {
  public:
    explicit uniform_frames(uint32_t count) noexcept : count_(count) {}

    uint32_t count() const noexcept { return count_; }
    uint32_t current() const noexcept { return cursor_.load().segment; }

    void submitted() noexcept {
        auto cursor = cursor_.load();
        while (cursor.status == phase::written &&
               !cursor_.compare_exchange_weak(cursor, {cursor.segment, phase::submitted})) {
        }
    }

    uint32_t before_write() noexcept {
        auto cursor = cursor_.load();
        while (cursor.status != phase::written) {
            const auto segment = cursor.status == phase::submitted ? next_segment(cursor.segment) : cursor.segment;
            if (cursor_.compare_exchange_weak(cursor, {segment, phase::written}))
                return segment;
        }
        return cursor.segment;
    }

    uint64_t try_begin_frame(uint64_t completed) {
        std::lock_guard lock(owners_gate_);
        auto cursor = cursor_.load();
        for (;;) {
            const auto next = next_segment(cursor.segment);
            if (owners_[next] > completed)
                return owners_[next];
            if (cursor_.compare_exchange_weak(cursor, {next, phase::unwritten}))
                return 0;
        }
    }

    void note_submission(uint32_t segments, uint64_t sequence) {
        if (segments == 0)
            return;
        std::lock_guard lock(owners_gate_);
        while (segments != 0) {
            owners_[static_cast<size_t>(std::countr_zero(segments))] = sequence;
            segments &= segments - 1;
        }
    }

    uint32_t busy_segments(uint64_t completed) {
        std::lock_guard lock(owners_gate_);
        const auto active = current();
        uint32_t busy{};
        for (uint32_t segment = 0; segment < count_; ++segment)
            busy += segment != active && owners_[segment] > completed ? 1u : 0u;
        return busy;
    }

  private:
    // NOLINTNEXTLINE(performance-enum-size): a 32-bit status keeps the lock-free cursor free of padding bytes.
    enum class phase : uint32_t { unwritten, written, submitted };
    // Natural alignment lets clang inline the cursor's CAS with libstdc++ instead of calling libatomic.
    struct alignas(8) frame_cursor {
        uint32_t segment{};
        phase status{phase::unwritten};
    };
    static_assert(std::atomic<frame_cursor>::is_always_lock_free);

    uint32_t next_segment(uint32_t segment) const noexcept { return (segment + 1) % count_; }

    const uint32_t count_;
    std::atomic<frame_cursor> cursor_{};
    std::mutex owners_gate_;
    std::array<uint64_t, gpu::max_frames_in_flight> owners_{};
};

} // namespace khaoz::vulkan
