#include "wide_magnitude.hpp"

#include <algorithm>
#include <cstdlib>

namespace khaoz::worlddata::map::wide_detail {

mutable_words scratch::take(std::size_t count) noexcept {
    if (count > available_.size()) {
        exhausted_ = true;
        return {};
    }
    const auto result = available_.first(count);
    available_ = available_.subspan(count);
    return result;
}

words trim(words value) noexcept {
    while (!value.empty() && value.back() == 0)
        value = value.first(value.size() - 1);
    return value;
}

int compare(words a, words b) noexcept {
    if (a.size() != b.size())
        return a.size() < b.size() ? -1 : 1;
    for (auto i = a.size(); i > 0; --i) {
        if (a[i - 1] != b[i - 1])
            return a[i - 1] < b[i - 1] ? -1 : 1;
    }
    return 0;
}

namespace {

word at(words value, std::size_t index) noexcept { return index < value.size() ? value[index] : 0; }

mutable_words copy(scratch& memory, words value) noexcept {
    auto result = memory.take(value.size());
    if (!result.empty())
        std::copy(value.begin(), value.end(), result.begin());
    return result;
}

mutable_words trim_mutable(mutable_words value) noexcept { return value.first(trim(value).size()); }

void subtract_from(mutable_words target, words subtrahend) noexcept {
    word borrow = 0;
    for (std::size_t i = 0; i < target.size(); ++i) {
        const auto left = target[i], right = at(subtrahend, i);
        const auto difference = left - right;
        target[i] = difference - borrow;
        borrow = (left < right) || (difference < borrow);
    }
}

std::size_t trailing_zeros(words value) noexcept {
    std::size_t index = 0;
    while (value[index] == 0)
        ++index;
    return index * 64 + static_cast<unsigned>(std::countr_zero(value[index]));
}

std::size_t bit_length(words value) noexcept {
    return (value.size() - 1) * 64 + static_cast<unsigned>(64 - std::countl_zero(value.back()));
}

mutable_words shift_right(mutable_words value, std::size_t bits) noexcept {
    const auto offset = bits / 64;
    const auto remainder = bits % 64;
    for (std::size_t i = offset; i < value.size(); ++i) {
        const auto high = remainder == 0 ? 0 : at(value, i + 1) << (64U - remainder);
        value[i - offset] = (value[i] >> remainder) | high;
    }
    return trim_mutable(value.first(value.size() - offset));
}

words shifted_left(scratch& memory, words value, std::size_t bits) noexcept {
    if (bits == 0)
        return value;
    const auto offset = bits / 64;
    const auto remainder = bits % 64;
    const auto count = (bit_length(value) + bits + 63) / 64;
    auto result = memory.take(count);
    if (result.empty())
        return {};
    std::fill_n(result.begin(), offset, 0);
    for (std::size_t i = offset; i < count; ++i) {
        const auto source = i - offset;
        const auto low = source == 0 || remainder == 0 ? 0 : value[source - 1] >> (64U - remainder);
        result[i] = (at(value, source) << remainder) | low;
    }
    return result;
}

bool is_unit(words value) noexcept { return value.size() == 1 && value.front() == 1; }

} // namespace

words add(scratch& memory, words a, words b) noexcept {
    if (a.empty() || b.empty())
        return a.empty() ? b : a;
    const auto count = std::max(a.size(), b.size());
    auto result = memory.take(count + 1);
    if (result.empty())
        return {};
    word carry = 0;
    for (std::size_t i = 0; i < count; ++i) {
        const auto left = at(a, i), right = at(b, i);
        const auto sum = left + right;
        result[i] = sum + carry;
        carry = (sum < left) || (result[i] < sum);
    }
    result.back() = carry;
    return trim(result);
}

words subtract(scratch& memory, difference_operands values) noexcept {
    const auto [larger, smaller] = values;
    if (smaller.empty())
        return larger;
    auto result = copy(memory, larger);
    if (result.empty())
        return {};
    subtract_from(result, smaller);
    return trim(result);
}

words multiply(scratch& memory, words a, words b) noexcept {
    if (a.empty() || b.empty())
        return {};
    if (is_unit(a) || is_unit(b))
        return is_unit(a) ? b : a;
    auto result = memory.take(a.size() + b.size());
    if (result.empty())
        return {};
    std::fill(result.begin(), result.end(), 0);
    for (std::size_t i = 0; i < a.size(); ++i) {
        word carry = 0;
        for (std::size_t j = 0; j < b.size(); ++j) {
            const auto p = product(a[i], b[j]) + uint128::from(result[i + j]) + uint128::from(carry);
            result[i + j] = p.low;
            carry = p.high;
        }
        result[i + b.size()] = carry;
    }
    return trim(result);
}

words gcd(scratch& memory, words a, words b) noexcept {
    if (a.empty() || b.empty())
        return a.empty() ? b : a;
    if (is_unit(a) || is_unit(b))
        return unit;
    auto left = copy(memory, a), right = copy(memory, b);
    if (memory.exhausted())
        return {};
    const auto common = std::min(trailing_zeros(left), trailing_zeros(right));
    left = shift_right(left, trailing_zeros(left));
    while (!right.empty()) {
        right = shift_right(right, trailing_zeros(right));
        if (compare(left, right) > 0)
            std::swap(left, right);
        subtract_from(right, left);
        right = trim_mutable(right);
    }
    return shifted_left(memory, left, common);
}

words divide_exact(scratch& memory, words numerator, words denominator) noexcept {
    if (is_unit(denominator) || numerator.empty())
        return numerator;
    if (compare(numerator, denominator) == 0)
        return unit;
    const auto shift = bit_length(numerator) - bit_length(denominator);
    auto remainder = copy(memory, numerator);
    auto aligned = copy(memory, shifted_left(memory, denominator, shift));
    auto result = memory.take(shift / 64 + 1);
    if (memory.exhausted())
        return {};
    std::fill(result.begin(), result.end(), 0);
    for (auto bit = shift + 1; bit > 0 && !remainder.empty(); --bit) {
        if (compare(remainder, aligned) >= 0) {
            subtract_from(remainder, aligned);
            remainder = trim_mutable(remainder);
            result[(bit - 1) / 64] |= word{1} << ((bit - 1) % 64);
        }
        aligned = shift_right(aligned, 1);
    }
    if (!remainder.empty())
        std::abort();
    return trim(result);
}

} // namespace khaoz::worlddata::map::wide_detail
