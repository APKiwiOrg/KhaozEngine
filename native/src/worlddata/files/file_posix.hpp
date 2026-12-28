#pragma once

#include <cerrno>
#include <cstddef>
#include <limits>

namespace khaoz::worlddata::files {

// macOS refuses to read or write more than INT_MAX bytes at once.
inline constexpr auto max_transfer = static_cast<std::size_t>(std::numeric_limits<int>::max());

template <typename Call> auto retry_interrupted(Call call) noexcept {
    auto value = call();
    while (value == -1 && errno == EINTR)
        value = call();
    return value;
}

} // namespace khaoz::worlddata::files
