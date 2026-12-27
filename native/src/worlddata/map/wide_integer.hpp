#pragma once

#include "int128.hpp"

#include "common/fp_scope.hpp"

#include <array>
#include <cstddef>
#include <span>

namespace khaoz::worlddata::map {

class wide_integer {
  public:
    static constexpr int coefficient_bits = 30 * 64 + 5;
    static constexpr int predicate_bits = 2 * (coefficient_bits + 2 * 64 + 2) + 1;
    static constexpr int limb_count = (predicate_bits + 63) / 64;
    static constexpr int storage_bytes = limb_count * 8;

    explicit wide_integer(std::int64_t value = 0) noexcept;
    wide_integer(const wide_integer& other) noexcept;
    wide_integer& operator=(const wide_integer& other) noexcept;

    static wide_integer load(std::span<const std::byte> bytes, int sign) noexcept;
    void write(std::span<std::byte> bytes) const noexcept;
    int bit_length() const noexcept;
    int trailing_zeros() const noexcept;
    int sign() const noexcept { return sign_; }
    int compare(const wide_integer& other) const noexcept;
    int compare_magnitude(const wide_integer& other) const noexcept;
    bool try_int64(std::int64_t& out) const noexcept;
    double to_double(const fp::FpScope&) const noexcept;

    wide_integer absolute() const noexcept;
    wide_integer operator-() const noexcept;
    wide_integer& operator+=(const wide_integer& other) noexcept;
    friend wide_integer operator+(wide_integer a, const wide_integer& b) noexcept { return a += b; }
    friend wide_integer operator-(wide_integer a, const wide_integer& b) noexcept { return a += -b; }
    friend wide_integer operator*(const wide_integer& a, const wide_integer& b) noexcept;
    void shift_right(int bits) noexcept;
    void shift_left(int bits) noexcept;

    static wide_integer gcd(wide_integer a, wide_integer b) noexcept;
    static wide_integer divide_exact(const wide_integer& numerator, const wide_integer& divisor) noexcept;

  private:
    void trim() noexcept;
    void subtract_magnitude(const wide_integer& other) noexcept;

    std::array<std::uint64_t, limb_count> limbs_;
    int length_{};
    int sign_{};
};

} // namespace khaoz::worlddata::map
