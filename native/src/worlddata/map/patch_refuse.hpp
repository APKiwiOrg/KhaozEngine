#pragma once

#include "refusal.hpp"

#include <exception>

namespace khaoz::worlddata::map::patch_wire {

struct malformed final : std::exception {};

struct refusal_failure final : std::exception {
    explicit refusal_failure(const refusal& value) noexcept : error(value) {}

    refusal error;
};

[[noreturn]] inline void reject(const refusal& error) { throw refusal_failure(error); }

} // namespace khaoz::worlddata::map::patch_wire
