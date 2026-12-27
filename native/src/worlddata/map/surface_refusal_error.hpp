#pragma once

#include "refusal.hpp"

#include <exception>

namespace khaoz::worlddata::map::surface_detail {

struct surface_refusal_error final : std::exception {
    explicit surface_refusal_error(const refusal& value) noexcept : detail(value) {}

    refusal detail;
};

[[noreturn]] inline void reject_surface(const refusal& detail) { throw surface_refusal_error(detail); }

} // namespace khaoz::worlddata::map::surface_detail
