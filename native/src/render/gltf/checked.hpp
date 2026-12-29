#pragma once

#include "refusal.hpp"

#include <cstdint>
#include <limits>

namespace khaoz::render::gltf {

// Sums and products of numbers from a file. An overflow stays marked and is a refusal when the value is taken.
class checked {
  public:
    constexpr checked(std::uint64_t value) noexcept : value_(value) {}

    friend constexpr checked operator+(checked left, checked right) noexcept {
        checked result{left.value_ + right.value_};
        result.overflowed_ = left.overflowed_ || right.overflowed_ || result.value_ < left.value_;
        return result;
    }

    friend constexpr checked operator*(checked left, checked right) noexcept {
        checked result{left.value_ * right.value_};
        result.overflowed_ =
            left.overflowed_ || right.overflowed_ || (left.value_ != 0 && result.value_ / left.value_ != right.value_);
        return result;
    }

    [[nodiscard]] std::uint64_t value(subject at) const {
        if (overflowed_)
            refuse(refusal_reason::arithmetic_overflow, at);
        return value_;
    }

  private:
    std::uint64_t value_;
    bool overflowed_ = false;
};

[[nodiscard]] inline std::uint32_t narrow_u32(std::uint64_t value, subject at) {
    constexpr std::uint64_t most = std::numeric_limits<std::uint32_t>::max();
    if (value > most)
        refuse(refusal_reason::number_over_32_bits, at, value, most);
    return static_cast<std::uint32_t>(value);
}

} // namespace khaoz::render::gltf
