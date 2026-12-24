#pragma once

#include <cstddef>

namespace khaoz::test {

/// The scalar C++ allocations of this thread so far, in an executable that compiles counted_allocations.cpp.
[[nodiscard]] std::size_t scalar_allocations() noexcept;

/// Lets this thread make so many more of them, then one fails.
void fail_allocation_after(std::size_t count) noexcept;

[[nodiscard]] bool allocation_failure_pending() noexcept;

} // namespace khaoz::test
