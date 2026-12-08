#include "dotnet_number_text.hpp"

#include <algorithm>
#include <array>
#include <charconv>
#include <cmath>
#include <cstddef>
#include <limits>
#include <stdexcept>
#include <string_view>
#include <system_error>

namespace khaoz::worlddata::json {
namespace {

void append_plain(std::string& output, std::string_view mantissa, int exponent) {
    const auto fraction = mantissa.size() > 1 ? mantissa.substr(2) : std::string_view{};
    if (exponent < 0) {
        output += "0.";
        output.append(static_cast<std::size_t>(-exponent - 1), '0');
        output.push_back(mantissa.front());
        output.append(fraction);
        return;
    }

    const auto places = static_cast<std::size_t>(exponent);
    const auto whole = std::min(places, fraction.size());
    output.push_back(mantissa.front());
    output.append(fraction.substr(0, whole));
    output.append(places - whole, '0');
    if (whole < fraction.size()) {
        output.push_back('.');
        output.append(fraction.substr(whole));
    }
}

template <typename Float> void append_float(const fp::FpScope&, std::string& output, Float value) {
    if (!std::isfinite(value)) {
        throw std::invalid_argument("A JSON number must be finite");
    }

    // Scientific to_chars selects shortest digits without preferring a shorter fixed-point layout.
    std::array<char, 32> buffer{};
    const auto [end, error] =
        std::to_chars(buffer.data(), buffer.data() + buffer.size(), value, std::chars_format::scientific);
    if (error != std::errc{}) {
        throw std::logic_error("The JSON floating-point text did not fit its buffer");
    }

    std::string_view text(buffer.data(), static_cast<std::size_t>(end - buffer.data()));
    if (text.front() == '-') {
        output.push_back('-');
        text.remove_prefix(1);
    }

    const auto marker = text.find('e');
    const auto mantissa = text.substr(0, marker);
    const auto exponent_text = text.substr(marker + 1);
    int exponent = 0;
    for (char digit : exponent_text.substr(1)) {
        exponent = exponent * 10 + (digit - '0');
    }
    if (exponent_text.front() == '-') {
        exponent = -exponent;
    }

    // .NET's general format switches at the width's round-trip digit count and below 10^-4.
    if (exponent >= -4 && exponent < std::numeric_limits<Float>::max_digits10) {
        append_plain(output, mantissa, exponent);
    } else {
        output.append(mantissa);
        output.push_back('E');
        output.append(exponent_text);
    }
}

} // namespace

void append_number(const fp::FpScope& scope, std::string& output, float value) { append_float(scope, output, value); }
void append_number(const fp::FpScope& scope, std::string& output, double value) { append_float(scope, output, value); }

} // namespace khaoz::worlddata::json
