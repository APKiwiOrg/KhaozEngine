#pragma once

#include <optional>
#include <stdexcept>
#include <utility>

namespace map_trace {

/// The value, or a failed test case where there is none. Lint follows this throw, not doctest's REQUIRE.
template <typename T> const T& required(const std::optional<T>& value) {
    if (!value)
        throw std::runtime_error("an expected value is missing");
    return *value;
}

template <typename T> T required(std::optional<T>&& value) {
    if (!value)
        throw std::runtime_error("an expected value is missing");
    return *std::move(value);
}

} // namespace map_trace
