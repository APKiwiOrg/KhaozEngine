#pragma once

#include "khaoz/khaoz_animation.h"

#include <cstdint>
#include <exception>

namespace khaoz::render::animation {

// A refusal on its way to the ABI. diagnostic is a string literal.
class failure final : public std::exception {
  public:
    failure(khaoz_status status, const khaoz_animation_refusal& details, const char* diagnostic) noexcept
        : status_(status), details_(details), diagnostic_(diagnostic) {}

    [[nodiscard]] const char* what() const noexcept override { return diagnostic_; }
    [[nodiscard]] khaoz_status status() const noexcept { return status_; }
    [[nodiscard]] const khaoz_animation_refusal& details() const noexcept { return details_; }

  private:
    khaoz_status status_;
    khaoz_animation_refusal details_;
    const char* diagnostic_;
};

struct where {
    uint32_t field{KHAOZ_ANIMATION_FIELD_NONE};
    uint32_t row{KHAOZ_ANIMATION_NONE};
    uint32_t element{KHAOZ_ANIMATION_NONE};
    uint32_t step{KHAOZ_ANIMATION_NONE};
};

struct found {
    uint64_t expected{};
    uint64_t actual{};
    khaoz_animation_token token{};
};

[[noreturn]] inline void refuse(uint32_t reason, where at, found values, const char* diagnostic,
                                khaoz_status status = KHAOZ_ERROR_INVALID_ARGUMENT) {
    khaoz_animation_refusal details{};
    details.reason = reason;
    details.field = at.field;
    details.step = at.step;
    details.row = at.row;
    details.element = at.element;
    details.token = values.token;
    details.expected = values.expected;
    details.actual = values.actual;
    throw failure(status, details, diagnostic);
}

} // namespace khaoz::render::animation
