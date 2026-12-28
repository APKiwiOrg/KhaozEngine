#pragma once

#include "exact_value.hpp"

#include <exception>

namespace khaoz::worlddata::map {

/// C#'s MapExactOverflowException.
struct not_exact final : std::exception {
    explicit not_exact(exact_status value) noexcept : status(value) {}

    exact_status status;
};

inline void require(exact_status status) {
    if (status != exact_status::ok)
        throw not_exact(status);
}

} // namespace khaoz::worlddata::map
