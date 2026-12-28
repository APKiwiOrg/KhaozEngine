#pragma once

#include <cstddef>
#include <cstdint>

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

enum class allocation_request : std::uint8_t { none, throwing, nothrow };

/// The request interrupted by the last injection on this thread.
[[nodiscard]] allocation_request failed_request() noexcept;

void cancel_allocation_failure() noexcept;

} // namespace khaoz::test
