#include "wide_integer.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <cmath>
#include <cstdlib>

namespace khaoz::worlddata::map {

wide_integer::wide_integer(std::int64_t value) noexcept {
    if (value != 0) {
        limbs_[0] = magnitude(value);
        length_ = 1;
        sign_ = value < 0 ? -1 : 1;
    }
}

wide_integer::wide_integer(const wide_integer& other) noexcept { *this = other; }

wide_integer& wide_integer::operator=(const wide_integer& other) noexcept {
    if (this != &other) {
        std::copy_n(other.limbs_.data(), other.length_, limbs_.data());
        length_ = other.length_;
        sign_ = other.sign_;
    }
    return *this;
}

wide_integer wide_integer::load(std::span<const std::byte> bytes, int sign) noexcept {
    if (bytes.size() > storage_bytes || (sign != -1 && sign != 1))
        std::abort();
    wide_integer result;
    result.length_ = static_cast<int>((bytes.size() + 7) / 8);
    result.sign_ = sign;
    std::fill_n(result.limbs_.data(), result.length_, 0);
    for (std::size_t i = 0; i < bytes.size(); ++i)
        result.limbs_[i / 8] |= std::to_integer<std::uint64_t>(bytes[i]) << ((i % 8) * 8);
    result.trim();
    return result;
}

void wide_integer::write(std::span<std::byte> bytes) const noexcept {
    if (bytes.size() != static_cast<std::size_t>((bit_length() + 7) / 8))
        std::abort();
    for (std::size_t i = 0; i < bytes.size(); ++i)
        bytes[i] = static_cast<std::byte>(limbs_[i / 8] >> ((i % 8) * 8));
}

void wide_integer::trim() noexcept {
    while (length_ > 0 && limbs_[length_ - 1] == 0)
        --length_;
    if (length_ == 0)
        sign_ = 0;
}

int wide_integer::bit_length() const noexcept {
    return length_ == 0 ? 0 : length_ * 64 - std::countl_zero(limbs_[length_ - 1]);
}

int wide_integer::trailing_zeros() const noexcept {
    for (int i = 0; i < length_; ++i)
        if (limbs_[i] != 0)
            return i * 64 + std::countr_zero(limbs_[i]);
    return 0;
}

int wide_integer::compare(const wide_integer& other) const noexcept {
    if (sign_ != other.sign_)
        return sign_ < other.sign_ ? -1 : 1;
    return sign_ * compare_magnitude(other);
}

int wide_integer::compare_magnitude(const wide_integer& other) const noexcept {
    if (length_ != other.length_)
        return length_ < other.length_ ? -1 : 1;
    for (int i = length_ - 1; i >= 0; --i)
        if (limbs_[i] != other.limbs_[i])
            return limbs_[i] < other.limbs_[i] ? -1 : 1;
    return 0;
}

bool wide_integer::try_int64(std::int64_t& out) const noexcept {
    out = 0;
    if (length_ == 0)
        return true;
    if (length_ > 1 || limbs_[0] > static_cast<std::uint64_t>(INT64_MAX) + (sign_ < 0))
        return false;
    out = std::bit_cast<std::int64_t>(sign_ < 0 ? std::uint64_t{0} - limbs_[0] : limbs_[0]);
    return true;
}

double wide_integer::to_double(const fp::FpScope&) const noexcept {
    if (sign_ == 0)
        return 0;
    const auto shift = std::max(0, bit_length() - 53);
    const auto limb = shift / 64;
    const auto offset = static_cast<unsigned>(shift % 64);
    auto leading = limbs_[limb] >> offset;
    if (offset != 0 && limb + 1 < length_)
        leading |= limbs_[limb + 1] << (64U - offset);
    // The managed BigInteger conversion truncates the magnitude to its top 53 bits.
    return sign_ * std::scalbn(static_cast<double>(leading), shift);
}

wide_integer wide_integer::absolute() const noexcept {
    auto result = *this;
    if (result.sign_ < 0)
        result.sign_ = 1;
    return result;
}

wide_integer wide_integer::operator-() const noexcept {
    auto result = *this;
    result.sign_ = -result.sign_;
    return result;
}

void wide_integer::subtract_magnitude(const wide_integer& other) noexcept {
    std::uint64_t borrow = 0;
    for (int i = 0; i < length_; ++i) {
        const auto subtrahend = i < other.length_ ? other.limbs_[i] : 0;
        const auto a = limbs_[i];
        const auto difference = a - subtrahend;
        limbs_[i] = difference - borrow;
        borrow = (a < subtrahend) || (difference < borrow);
    }
    trim();
}

wide_integer& wide_integer::operator+=(const wide_integer& other) noexcept {
    if (sign_ == 0)
        return *this = other;
    if (other.sign_ == 0)
        return *this;
    if (sign_ != other.sign_) {
        if (compare_magnitude(other) >= 0) {
            subtract_magnitude(other);
        } else {
            auto result = other;
            result.subtract_magnitude(*this);
            *this = result;
        }
        return *this;
    }
    const auto count = std::max(length_, other.length_);
    std::uint64_t carry = 0;
    for (int i = 0; i < count; ++i) {
        const auto a = i < length_ ? limbs_[i] : 0;
        const auto b = i < other.length_ ? other.limbs_[i] : 0;
        const auto sum = a + b;
        limbs_[i] = sum + carry;
        carry = (sum < a) || (limbs_[i] < sum);
    }
    length_ = count;
    if (carry != 0) {
        if (length_ == limb_count)
            std::abort();
        limbs_[length_++] = carry;
    }
    return *this;
}

wide_integer operator*(const wide_integer& a, const wide_integer& b) noexcept {
    wide_integer result;
    if (a.sign_ == 0 || b.sign_ == 0)
        return result;
    if (a.length_ + b.length_ - 1 > wide_integer::limb_count)
        std::abort();
    result.length_ = std::min(a.length_ + b.length_, wide_integer::limb_count);
    result.sign_ = a.sign_ * b.sign_;
    std::fill_n(result.limbs_.data(), result.length_, 0);
    for (int i = 0; i < a.length_; ++i) {
        std::uint64_t carry = 0;
        for (int j = 0; j < b.length_; ++j) {
            const auto value =
                product(a.limbs_[i], b.limbs_[j]) + uint128::from(result.limbs_[i + j]) + uint128::from(carry);
            result.limbs_[i + j] = value.low;
            carry = value.high;
        }
        if (i + b.length_ < result.length_)
            result.limbs_[i + b.length_] = carry;
        else if (carry != 0)
            std::abort();
    }
    result.trim();
    return result;
}

void wide_integer::shift_right(int bits) noexcept {
    if (bits < 0)
        std::abort();
    const auto limbs = bits / 64;
    const auto offset = static_cast<unsigned>(bits % 64);
    const auto count = std::max(length_ - limbs, 0);
    for (int i = 0; i < count; ++i) {
        const auto source = i + limbs;
        const auto high = offset != 0 && source + 1 < length_ ? limbs_[source + 1] << (64U - offset) : 0;
        limbs_[i] = (limbs_[source] >> offset) | high;
    }
    length_ = count;
    trim();
}

void wide_integer::shift_left(int bits) noexcept {
    if (bits < 0)
        std::abort();
    if (sign_ == 0 || bits == 0)
        return;
    const auto remaining = limb_count * 64 - bit_length();
    if (bits > remaining)
        std::abort();
    const auto limbs = bits / 64;
    const auto offset = static_cast<unsigned>(bits % 64);
    const auto count = (bit_length() + bits + 63) / 64;
    for (int i = count - 1; i >= limbs; --i) {
        const auto source = i - limbs;
        const auto low = offset != 0 && source > 0 ? limbs_[source - 1] >> (64U - offset) : 0;
        limbs_[i] = (source < length_ ? limbs_[source] << offset : 0) | low;
    }
    std::fill_n(limbs_.data(), limbs, 0);
    length_ = count;
}

wide_integer wide_integer::gcd(wide_integer a, wide_integer b) noexcept {
    if (a.sign_ == 0)
        return b.absolute();
    if (b.sign_ == 0)
        return a.absolute();
    if (a.length_ == 1 && b.length_ == 1) {
        a.limbs_[0] = map::gcd(uint128::from(a.limbs_[0]), uint128::from(b.limbs_[0])).low;
        a.sign_ = 1;
        return a;
    }
    a.sign_ = b.sign_ = 1;
    const auto zeros = std::min(a.trailing_zeros(), b.trailing_zeros());
    a.shift_right(a.trailing_zeros());
    while (b.sign_ != 0) {
        b.shift_right(b.trailing_zeros());
        if (a.compare_magnitude(b) > 0)
            std::swap(a, b);
        b.subtract_magnitude(a);
    }
    a.shift_left(zeros);
    return a;
}

wide_integer wide_integer::divide_exact(const wide_integer& numerator, const wide_integer& divisor) noexcept {
    if (divisor.sign_ == 0)
        std::abort();
    if (numerator.sign_ == 0)
        return wide_integer{};
    const auto shift = numerator.bit_length() - divisor.bit_length();
    if (shift < 0)
        std::abort();
    wide_integer quotient;
    quotient.sign_ = numerator.sign_ * divisor.sign_;
    if (numerator.length_ <= 2) {
        const auto n = uint128{numerator.length_ == 2 ? numerator.limbs_[1] : 0, numerator.limbs_[0]};
        const auto d = uint128{divisor.length_ == 2 ? divisor.limbs_[1] : 0, divisor.limbs_[0]};
        const auto [q, r] = divide(n, d);
        if (r)
            std::abort();
        quotient.length_ = q.high != 0 ? 2 : 1;
        quotient.limbs_[0] = q.low;
        quotient.limbs_[1] = q.high;
        return quotient;
    }
    quotient.length_ = shift / 64 + 1;
    std::fill_n(quotient.limbs_.data(), quotient.length_, 0);
    auto remainder = numerator.absolute();
    auto aligned = divisor.absolute();
    aligned.shift_left(shift);
    for (int i = shift; i >= 0 && remainder.sign_ != 0; --i, aligned.shift_right(1)) {
        if (remainder.compare_magnitude(aligned) >= 0) {
            remainder.subtract_magnitude(aligned);
            quotient.limbs_[i / 64] |= std::uint64_t{1} << static_cast<unsigned>(i % 64);
        }
    }
    if (remainder.sign_ != 0)
        std::abort();
    quotient.trim();
    return quotient;
}

} // namespace khaoz::worlddata::map
