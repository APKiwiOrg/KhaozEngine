#include "map_wide_cases.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <type_traits>

namespace map_wide_tests {
namespace {

constexpr source_fraction fraction(int sign, std::uint64_t n, std::uint64_t d) noexcept {
    return {sign, {-1, n}, {-1, d}};
}

constexpr std::array borders{
    fraction(1, 0, 1),
    fraction(1, 1, 1),
    fraction(-1, 1, 1),
    fraction(-1, std::uint64_t{1} << 63U, 1),
    fraction(1, std::uint64_t{1} << 63U, 1),
    fraction(1, INT64_MAX, 1),
    fraction(1, 1, INT64_MAX),
    fraction(1, 1, std::uint64_t{1} << 63U),
    fraction(1, (std::uint64_t{1} << 53U) + 3, 1),
    fraction(-1, (std::uint64_t{1} << 53U) + 3, 1),
    fraction(1, (std::uint64_t{1} << 54U) - 1, 1),
    fraction(1, UINT64_MAX, UINT64_MAX - 2),
    source_fraction{1, {1024, 1}, {1024, 3}},
    source_fraction{-1, {1024, 1}, {1024, 3}},
    source_fraction{1, {1024, 1}, {-1, 1}},
    source_fraction{1, {-1, 1}, {1074, 0}},
    source_fraction{1, {1024, 1, -1, true}, {-1, 1}},
    source_fraction{1, {1024, 0}, {-1, 1}},
    source_fraction{1, {-1, 1}, {1024, 1, -1, true}},
    source_fraction{1, {-1, 1}, {1024, 0}},
};

std::uint64_t next(std::uint64_t& state) noexcept {
    state ^= state >> 12U;
    state ^= state << 25U;
    state ^= state >> 27U;
    return state * 2685821657736338717ULL;
}

int leading_bit(std::string_view kind, int index) noexcept {
    if (kind == "spill")
        return 62 + index % 5;
    if (kind == "bits128")
        return 127;
    if (kind == "bits256")
        return 255;
    if (kind == "bits512")
        return 511;
    return kind == "large" ? 4207 : -1;
}

wide_detail::words span_of(const source_part& part, std::span<std::uint64_t> storage) {
    if (part.bit < 0)
        return {&part.low, 1};
    const auto bit = static_cast<unsigned>(part.bit);
    if (part.below_power && part.low != 0) {
        const auto count = (bit + 63U) / 64U;
        auto below = storage.first(count);
        std::fill(below.begin(), below.end(), UINT64_MAX);
        below.front() -= part.low - 1;
        if (bit % 64 != 0)
            below.back() &= (std::uint64_t{1} << (bit % 64)) - 1;
        return below;
    }
    const auto count = bit / 64 + 1;
    std::fill_n(storage.begin(), count, 0);
    storage.front() = part.low;
    storage[count - 1] += std::uint64_t{1} << (bit % 64);
    if (part.extra_bit >= 0) {
        const auto extra = static_cast<unsigned>(part.extra_bit);
        storage[extra / 64] += std::uint64_t{1} << (extra % 64);
    }
    return storage.first(count);
}

template <class T> void write_le(std::vector<std::byte>& buffer, T value) {
    const auto bits = static_cast<std::make_unsigned_t<T>>(value);
    for (std::size_t i = 0; i < sizeof(T); ++i)
        buffer.push_back(static_cast<std::byte>(bits >> (i * 8)));
}

std::size_t byte_count(wide_detail::words value) noexcept {
    return value.empty() ? 0 : (value.size() - 1) * 8 + (std::bit_width(value.back()) + 7) / 8;
}

std::uint64_t byte_at(wide_detail::words value, std::size_t i) noexcept {
    return (value[i / 8] >> ((i % 8) * 8)) & 255U;
}

void write_magnitude(std::vector<std::byte>& bytes, wide_detail::words value) {
    const auto size = byte_count(value);
    write_le(bytes, static_cast<std::int32_t>(size));
    for (std::size_t i = 0; i < size; ++i)
        bytes.push_back(static_cast<std::byte>(byte_at(value, i)));
}

void write_fraction(std::vector<std::byte>& bytes, const wide_rational& value) {
    const auto parts = value.parts();
    write_le(bytes, parts.sign);
    write_magnitude(bytes, parts.numerator);
    write_magnitude(bytes, parts.denominator);
}

void append_hex(std::string& description, wide_detail::words value) {
    constexpr std::string_view digits = "0123456789abcdef";
    if (value.empty())
        description.append("00");
    for (auto i = byte_count(value); i > 0; --i) {
        const auto byte = byte_at(value, i - 1);
        description += digits[byte >> 4U];
        description += digits[byte & 15U];
    }
}

} // namespace

sample generate(std::string_view kind, std::uint64_t seed, int index) {
    std::uint64_t state = seed + static_cast<std::uint64_t>(index) * 0x9e3779b97f4a7c15ULL;
    const auto a = next(state), b = next(state), c = next(state), d = next(state);
    const int sa = index % 2 == 0 ? 1 : -1, sb = index % 3 == 0 ? -1 : 1;
    const auto i = static_cast<std::size_t>(index);
    source_fraction left, right;
    if (kind == "borders") {
        left = borders[i % borders.size()];
        right = borders[(i + i / borders.size()) % borders.size()];
    } else if (kind == "equal-denominator" || kind == "multiple-denominator" || kind == "cancellation") {
        const auto exponent = index % 2 == 0 ? 20 : 129;
        left = {sa, {-1, (a & UINT32_MAX) | 1U}, {exponent, 0}};
        if (kind == "cancellation") {
            if (index % 3 == 0)
                right = {-left.sign, left.numerator, left.denominator};
            else if (index % 3 == 1)
                right = {left.sign, left.denominator, left.numerator};
            else
                right = left;
        } else {
            right = {sb, {-1, (c & UINT32_MAX) | 1U}, {kind == "equal-denominator" ? exponent : exponent + 19, 0}};
        }
    } else if (const auto shift = leading_bit(kind, index); shift >= 0) {
        const auto extra = shift >= 127 && shift <= 511 ? shift - 2 - shift / 128 - index % 19 : -1;
        left = {sa, {shift, a & UINT32_MAX, extra}, {shift - index % 4, (b & UINT32_MAX) | 1U}};
        right = {sb, {shift - index % 3, c & UINT32_MAX}, {shift - index % 6, (d & UINT32_MAX) | 1U}};
    } else {
        const bool word = kind == "word";
        left = fraction(sa, index % 31 == 0 ? 0 : word ? a : a % 1048577, word ? b | 1U : b % 64 + 1);
        right = fraction(sb, index % 17 == 0 ? 0 : word ? c : c % 1048577, word ? d | 1U : d % 64 + 1);
    }
    constexpr auto mask = std::uint64_t{0xfffffffffffff};
    const auto wave = static_cast<std::uint64_t>(index / 2048 % 4);
    const std::array<std::uint64_t, 4> fractions{0, 1, mask, a & mask};
    const auto bits = ((wave % 2) << 63U) | (static_cast<std::uint64_t>(index % 2048) << 52U) | fractions[wave];
    return {left, right, bits, index};
}

wide_rational read(source_fraction value, wide_rational_storage storage) {
    std::array<std::uint64_t, 68> numerator, denominator;
    wide_rational out;
    const auto result = wide_rational::make(
        {value.sign, span_of(value.numerator, numerator), span_of(value.denominator, denominator)}, storage, out);
    REQUIRE(result == exact_status::ok);
    return out;
}

std::string describe(const wide_rational& value) {
    const auto parts = value.parts();
    std::string description = parts.sign < 0 ? "-" : "";
    append_hex(description, parts.numerator);
    description += '/';
    append_hex(description, parts.denominator);
    return description;
}

void answer::write(std::vector<std::byte>& bytes) const {
    write_le(bytes, static_cast<std::int32_t>(status));
    write_le(bytes, scalar);
    write_fraction(bytes, value);
    write_fraction(bytes, second);
}

std::string answer::describe() const {
    auto text = std::to_string(static_cast<int>(status));
    text.append(" ").append(std::to_string(scalar)).append(" ").append(map_wide_tests::describe(value));
    return text.append(" ").append(map_wide_tests::describe(second));
}

} // namespace map_wide_tests
