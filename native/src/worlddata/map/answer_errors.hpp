#pragma once

#include "exact_value.hpp"
#include "refusal.hpp"

#include <exception>
#include <optional>
#include <utility>

namespace khaoz::worlddata::map {

/// C#'s MapSurfaceCapacityException.
struct limit_reached final : std::exception {
    explicit limit_reached(refusal error) noexcept : detail(std::move(error)) {}

    refusal detail;
};

/// C#'s MapExactOverflowException.
struct not_exact final : std::exception {
    explicit not_exact(exact_status value) noexcept : status(value) {}

    exact_status status;
};

inline void require(const std::optional<refusal>& reached) {
    if (reached)
        throw limit_reached(*reached);
}

inline void require(exact_status status) {
    if (status != exact_status::ok)
        throw not_exact(status);
}

} // namespace khaoz::worlddata::map
