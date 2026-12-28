#include "file_text.hpp"

#include "../json/utf16_text.hpp"

#include <array>
#include <cstdint>

namespace khaoz::worlddata::tiles {
namespace {

constexpr std::string_view replacement = "\xef\xbf\xbd";

std::uint32_t code_unit(std::string_view bytes, bool big_endian) noexcept {
    std::uint32_t value = 0;
    for (std::size_t index = 0; index < bytes.size(); ++index) {
        const auto digit = static_cast<unsigned char>(bytes[big_endian ? index : bytes.size() - index - 1]);
        value = (value << 8U) | digit;
    }
    return value;
}

std::string read_utf16(std::string_view bytes, bool big_endian) {
    std::u16string units;
    units.reserve(bytes.size() / 2);
    while (bytes.size() >= 2) {
        units.push_back(static_cast<char16_t>(code_unit(bytes.substr(0, 2), big_endian)));
        bytes.remove_prefix(2);
    }
    std::string text;
    text.reserve(units.size());
    json::append_utf8(text, units);
    if (!bytes.empty())
        text += replacement;
    return text;
}

std::string read_utf32(std::string_view bytes, bool big_endian) {
    std::string text;
    text.reserve(bytes.size() / 4);
    while (bytes.size() >= 4) {
        auto scalar = code_unit(bytes.substr(0, 4), big_endian);
        bytes.remove_prefix(4);
        if (scalar > 0x10FFFFU || (scalar >= 0xD800U && scalar <= 0xDFFFU))
            scalar = 0xFFFDU;
        if (scalar < 0x10000U) {
            const auto unit = static_cast<char16_t>(scalar);
            json::append_utf8(text, {&unit, 1});
        } else {
            scalar -= 0x10000U;
            const std::array units{static_cast<char16_t>(0xD800U + (scalar >> 10U)),
                                   static_cast<char16_t>(0xDC00U + (scalar & 0x3FFU))};
            json::append_utf8(text, {units.data(), units.size()});
        }
    }
    if (!bytes.empty())
        text += replacement;
    return text;
}

struct utf8_unit {
    std::size_t consumed;
    bool valid;
};

// Replacement fallback consumes the longest valid prefix of an incomplete scalar.
utf8_unit next_utf8(std::string_view bytes) noexcept {
    const auto lead = static_cast<unsigned char>(bytes.front());
    if (lead < 0x80U)
        return {1, true};
    if (lead < 0xC2U || lead > 0xF4U)
        return {1, false};
    const std::size_t width = lead < 0xE0U ? 2 : (lead < 0xF0U ? 3 : 4);
    for (std::size_t index = 1; index < width; ++index) {
        if (index >= bytes.size())
            return {index, false};
        const auto trail = static_cast<unsigned char>(bytes[index]);
        if (trail < 0x80U || trail > 0xBFU)
            return {index, false};
        if (index == 1 && ((lead == 0xE0U && trail < 0xA0U) || (lead == 0xEDU && trail >= 0xA0U) ||
                           (lead == 0xF0U && trail < 0x90U) || (lead == 0xF4U && trail >= 0x90U)))
            return {1, false};
    }
    return {width, true};
}

file_text_snapshot read_utf8(std::string_view bytes) {
    std::string replaced;
    std::size_t kept = 0;
    for (std::size_t offset = 0; offset < bytes.size();) {
        const auto unit = next_utf8(bytes.substr(offset));
        if (!unit.valid) {
            replaced.append(bytes.substr(kept, offset - kept));
            replaced += replacement;
            kept = offset + unit.consumed;
        }
        offset += unit.consumed;
    }
    if (kept == 0)
        return bytes;
    replaced.append(bytes.substr(kept));
    return replaced;
}

} // namespace

file_text_snapshot decode_file_text(std::string_view bytes) {
    if (bytes.starts_with(std::string_view("\xff\xfe\0\0", 4)))
        return read_utf32(bytes.substr(4), false);
    if (bytes.starts_with(std::string_view("\0\0\xfe\xff", 4)))
        return read_utf32(bytes.substr(4), true);
    if (bytes.starts_with("\xff\xfe"))
        return read_utf16(bytes.substr(2), false);
    if (bytes.starts_with("\xfe\xff"))
        return read_utf16(bytes.substr(2), true);
    if (bytes.starts_with("\xef\xbb\xbf"))
        bytes.remove_prefix(3);
    return read_utf8(bytes);
}

std::string_view text_view(const file_text_snapshot& text) {
    return std::visit([](const auto& part) { return std::string_view(part); }, text);
}

} // namespace khaoz::worlddata::tiles
