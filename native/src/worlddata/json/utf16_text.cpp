#include "utf16_text.hpp"

#include <cstddef>

namespace khaoz::worlddata::json {
namespace {

constexpr bool leads_pair(char16_t unit) noexcept { return unit >= 0xD800U && unit <= 0xDBFFU; }
constexpr bool ends_pair(char16_t unit) noexcept { return unit >= 0xDC00U && unit <= 0xDFFFU; }

void append_scalar(std::string& text, unsigned value) {
    const auto trail = [&](unsigned shift) { text.push_back(static_cast<char>(0x80U | ((value >> shift) & 0x3FU))); };
    if (value < 0x80U) {
        text.push_back(static_cast<char>(value));
    } else if (value < 0x800U) {
        text.push_back(static_cast<char>(0xC0U | (value >> 6U)));
        trail(0);
    } else if (value < 0x10000U) {
        text.push_back(static_cast<char>(0xE0U | (value >> 12U)));
        trail(6);
        trail(0);
    } else {
        text.push_back(static_cast<char>(0xF0U | (value >> 18U)));
        trail(12);
        trail(6);
        trail(0);
    }
}

} // namespace

bool pairs_up(std::u16string_view units) noexcept {
    for (std::size_t index = 0; index < units.size(); ++index) {
        if (leads_pair(units[index])) {
            ++index;
            if (index == units.size() || !ends_pair(units[index]))
                return false;
        } else if (ends_pair(units[index])) {
            return false;
        }
    }
    return true;
}

void append_utf8(std::string& text, std::u16string_view units) {
    for (std::size_t i = 0; i < units.size(); ++i) {
        unsigned value = units[i];
        if (leads_pair(units[i]) && i + 1 < units.size() && ends_pair(units[i + 1])) {
            value = 0x10000U + ((value - 0xD800U) << 10U) + (units[++i] - 0xDC00U);
        } else if (leads_pair(units[i]) || ends_pair(units[i])) {
            value = 0xFFFDU;
        }
        append_scalar(text, value);
    }
}

} // namespace khaoz::worlddata::json
