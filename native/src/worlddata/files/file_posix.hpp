#pragma once

#include <cerrno>

namespace khaoz::worlddata::files {

template <typename Call> auto retry_interrupted(Call call) noexcept {
    auto value = call();
    while (value == -1 && errno == EINTR)
        value = call();
    return value;
}

} // namespace khaoz::worlddata::files
