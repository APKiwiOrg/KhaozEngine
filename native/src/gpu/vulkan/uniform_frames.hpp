#pragma once

#include <atomic>
#include <cstdint>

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

    void begin_frame() noexcept {
        auto cursor = cursor_.load();
        while (!cursor_.compare_exchange_weak(cursor, {next_segment(cursor.segment), phase::unwritten})) {
        }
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
};

} // namespace khaoz::vulkan
