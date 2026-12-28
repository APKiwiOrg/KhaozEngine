#include "decoded_file.hpp"

#include "../json/utf16_text.hpp"

#include "abi/utf8.hpp"

#include <cstddef>
#include <cstdint>

namespace khaoz::worlddata::map {
namespace {

constexpr std::string_view replacement = "\xEF\xBF\xBD";

// One U+FFFD for each maximal ill-formed subsequence, as Encoding.UTF8 decodes.
std::string repaired(std::string_view bytes) {
    std::string text;
    text.reserve(bytes.size());
    std::size_t at = 0;
    while (at < bytes.size()) {
        const auto lead = static_cast<unsigned char>(bytes[at]);
        const std::size_t length = lead < 0x80U   ? 1
                                   : lead < 0xC2U ? 0
                                   : lead < 0xE0U ? 2
                                   : lead < 0xF0U ? 3
                                   : lead < 0xF5U ? 4
                                                  : 0;
        std::size_t good = length == 0 ? 0 : 1;
        const unsigned low = lead == 0xE0U ? 0xA0U : lead == 0xF0U ? 0x90U : 0x80U;
        const unsigned high = lead == 0xEDU ? 0x9FU : lead == 0xF4U ? 0x8FU : 0xBFU;
        while (good != 0 && good < length && at + good < bytes.size()) {
            const unsigned next = static_cast<unsigned char>(bytes[at + good]);
            if (next < (good == 1 ? low : 0x80U) || next > (good == 1 ? high : 0xBFU))
                break;
            ++good;
        }
        if (good != 0 && good == length) {
            text.append(bytes.substr(at, length));
        } else {
            text.append(replacement);
        }
        at += good == 0 ? 1 : good;
    }
    return text;
}

std::string from_utf16(std::string_view bytes, bool big_endian) {
    std::u16string units;
    units.reserve(bytes.size() / 2 + 1);
    for (std::size_t at = 0; at + 1 < bytes.size(); at += 2) {
        const unsigned first = static_cast<unsigned char>(bytes[at]);
        const unsigned second = static_cast<unsigned char>(bytes[at + 1]);
        units.push_back(static_cast<char16_t>(big_endian ? (first << 8U) | second : (second << 8U) | first));
    }
    if (bytes.size() % 2 != 0)
        units.push_back(u'\uFFFD');
    std::string text;
    json::append_utf8(text, units);
    return text;
}

std::string from_utf32(std::string_view bytes, bool big_endian) {
    std::u16string units;
    units.reserve(bytes.size() / 4 + 1);
    for (std::size_t at = 0; at + 3 < bytes.size(); at += 4) {
        std::uint32_t scalar = 0;
        for (std::size_t i = 0; i < 4; ++i)
            scalar = (scalar << 8U) | static_cast<unsigned char>(bytes[at + (big_endian ? i : 3 - i)]);
        if (scalar > 0x10FFFFU || (scalar >= 0xD800U && scalar <= 0xDFFFU)) {
            units.push_back(u'\uFFFD');
        } else if (scalar >= 0x10000U) {
            units.push_back(static_cast<char16_t>(0xD800U + ((scalar - 0x10000U) >> 10U)));
            units.push_back(static_cast<char16_t>(0xDC00U + ((scalar - 0x10000U) & 0x3FFU)));
        } else {
            units.push_back(static_cast<char16_t>(scalar));
        }
    }
    if (bytes.size() % 4 != 0)
        units.push_back(u'\uFFFD');
    std::string text;
    json::append_utf8(text, units);
    return text;
}

} // namespace

std::string decoded_file(std::string_view bytes) {
    using namespace std::string_view_literals;
    if (bytes.starts_with("\x00\x00\xFE\xFF"sv))
        return from_utf32(bytes.substr(4), true);
    if (bytes.starts_with("\xFF\xFE\x00\x00"sv))
        return from_utf32(bytes.substr(4), false);
    if (bytes.starts_with("\xFE\xFF"sv))
        return from_utf16(bytes.substr(2), true);
    if (bytes.starts_with("\xFF\xFE"sv))
        return from_utf16(bytes.substr(2), false);
    if (bytes.starts_with("\xEF\xBB\xBF"sv))
        bytes.remove_prefix(3);
    return abi::valid_utf8(bytes) ? std::string(bytes) : repaired(bytes);
}

} // namespace khaoz::worlddata::map
