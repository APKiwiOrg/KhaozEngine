#pragma once

#include <cstddef>

namespace khaoz::test {

/// The scalar C++ allocations of this thread so far, in an executable that compiles counted_allocations.cpp.
[[nodiscard]] std::size_t scalar_allocations() noexcept;

/// The allocations of this thread less its deletes. It is negative after deleting what other threads have allocated.
[[nodiscard]] std::ptrdiff_t live_allocations() noexcept;

/// Lets this thread make so many more of them, then one fails.
void fail_allocation_after(std::size_t count) noexcept;

[[nodiscard]] bool allocation_failure_pending() noexcept;

void cancel_allocation_failure() noexcept;

/// The most bytes this thread had live at one time, over what it had when the watch started.
class byte_watch {
  public:
    byte_watch() noexcept;
    [[nodiscard]] std::size_t peak() const noexcept;

  private:
    std::ptrdiff_t start_;
};

} // namespace khaoz::test
