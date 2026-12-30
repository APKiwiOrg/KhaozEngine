#include "water_body.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <string>
#include <vector>

namespace khaoz::worlddata::map {
namespace {

std::string decimal(wide_detail::words words) {
    if (words.empty())
        return "0";
    if (words.size() == 1)
        return std::to_string(words.front());

    constexpr auto base = std::uint64_t{10'000'000'000'000'000'000ULL};
    std::vector<std::uint64_t> chunks;
    std::vector<std::uint64_t> quotient(words.begin(), words.end());
    while (!quotient.empty()) {
        std::uint64_t remainder = 0;
        for (auto i = quotient.size(); i > 0; --i) {
            const auto division = divide(uint128{remainder, quotient[i - 1]}, uint128::from(base));
            quotient[i - 1] = division.quotient.low;
            remainder = division.remainder.low;
        }
        chunks.push_back(remainder);
        while (!quotient.empty() && quotient.back() == 0)
            quotient.pop_back();
    }
    std::string result = std::to_string(chunks.back());
    for (auto i = chunks.size() - 1; i > 0; --i) {
        const auto digits = std::to_string(chunks[i - 1]);
        result.append(19 - digits.size(), '0').append(digits);
    }
    return result;
}

} // namespace

std::string water_rational_text(const wide_rational& value) {
    const auto parts = value.parts();
    auto result = parts.sign < 0 ? "-" + decimal(parts.numerator) : decimal(parts.numerator);
    if (wide_detail::compare(parts.denominator, wide_detail::unit) != 0)
        result += "/" + decimal(parts.denominator);
    return result;
}

std::string water_rational_text(exact_value value) {
    auto result = std::to_string(value.numerator());
    if (value.denominator() != 1)
        result += "/" + std::to_string(value.denominator());
    return result;
}

} // namespace khaoz::worlddata::map
