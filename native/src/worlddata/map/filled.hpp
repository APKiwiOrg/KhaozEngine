#pragma once

#include <optional>

namespace khaoz::worlddata::map {

/// A slot that the caller has just filled or tested.
template <typename T> [[nodiscard]] const T& filled(const std::optional<T>& slot) noexcept {
    // NOLINTNEXTLINE(bugprone-unchecked-optional-access) every caller names a slot it knows is filled
    return *slot;
}

} // namespace khaoz::worlddata::map
