#pragma once

#include <cstddef>

namespace khaoz::test {

/// The scalar C++ allocations of this thread so far, in an executable that compiles counted_allocations.cpp.
[[nodiscard]] std::size_t scalar_allocations() noexcept;

} // namespace khaoz::test
