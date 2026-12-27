#pragma once

#include "refusal.hpp"

#include <exception>

namespace khaoz::worlddata::map {

/// Carries the first refusal out of a reader or writer, never out of this folder.
struct refusal_error final : std::exception {
    explicit refusal_error(const refusal& value) noexcept : detail(value) {}

    refusal detail;
};

[[noreturn]] inline void reject(const refusal& detail) { throw refusal_error(detail); }

} // namespace khaoz::worlddata::map
