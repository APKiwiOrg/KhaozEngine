#pragma once

#include <cstddef>

namespace khaoz::test {

/// The scalar C++ allocations of this thread so far, in an executable that compiles counted_allocations.cpp.
[[nodiscard]] std::size_t scalar_allocations() noexcept;

/// The allocations of this thread less its deletes. It is negative after deleting what other threads have allocated.
[[nodiscard]] std::ptrdiff_t live_allocations() noexcept;

/// Bytes asked for and not yet deleted, by the calling thread only: a block that another thread frees stays in the sum.
[[nodiscard]] std::ptrdiff_t live_bytes() noexcept;

/// The highest live_bytes of this thread since the last reset_peak_bytes.
[[nodiscard]] std::ptrdiff_t peak_bytes() noexcept;

void reset_peak_bytes() noexcept;

/// Lets this thread make so many more of them, then one fails.
void fail_allocation_after(std::size_t count) noexcept;

[[nodiscard]] bool allocation_failure_pending() noexcept;

void cancel_allocation_failure() noexcept;

void on_next_allocation(void (*callback)(void*), void* context) noexcept;

/// Calls it after each allocation of this thread, when its bytes are counted. The callback allocates nothing.
void after_each_allocation(void (*callback)(void*), void* context) noexcept;

} // namespace khaoz::test
