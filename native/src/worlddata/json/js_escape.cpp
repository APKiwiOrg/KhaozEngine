#include "js_escape.hpp"

#include "ascii_run.hpp"

#include <cstddef>
#include <string_view>

namespace khaoz::worlddata::json {
namespace {

void append_hex_escape(std::string& output, unsigned value) {
    constexpr std::string_view hex = "0123456789ABCDEF";
    output += "\\u";
    for (unsigned shift : {12U, 8U, 4U, 0U}) {
        output.push_back(hex[(value >> shift) & 0xFU]);
    }
}

struct scalar {
    unsigned value;
    std::size_t bytes;
};

scalar decode_scalar(std::string_view utf8) {
    const auto lead = static_cast<unsigned char>(utf8.front());
    if (lead < 0x80U) {
        return {lead, 1};
    }
    if (lead < 0xC2U || lead > 0xF4U) {
        return {0xFFFDU, 1};
    }

    const unsigned width = lead < 0xE0U ? 2U : (lead < 0xF0U ? 3U : 4U);
    unsigned value = lead & (0x7FU >> width);
    for (unsigned index = 1; index < width; ++index) {
        if (index == utf8.size()) {
            return {0xFFFDU, index};
        }
        const auto next = static_cast<unsigned char>(utf8[index]);
        if (next < 0x80U || next > 0xBFU) {
            return {0xFFFDU, index};
        }
        if (index == 1U && ((lead == 0xE0U && next < 0xA0U) || (lead == 0xEDU && next > 0x9FU) ||
                            (lead == 0xF0U && next < 0x90U) || (lead == 0xF4U && next > 0x8FU))) {
            return {0xFFFDU, 1};
        }
        value = (value << 6U) | (next & 0x3FU);
    }
    return {value, width};
}

constexpr bool plain(unsigned value) {
    return value >= 0x20U && value < 0x7FU && value != '"' && value != '&' && value != '\'' && value != '+' &&
           value != '<' && value != '>' && value != '`' && value != '\\';
}

void append_scalar(std::string& output, unsigned value) {
    switch (value) {
    case '\b':
        output += "\\b";
        return;
    case '\t':
        output += "\\t";
        return;
    case '\n':
        output += "\\n";
        return;
    case '\f':
        output += "\\f";
        return;
    case '\r':
        output += "\\r";
        return;
    case '\\':
        output += "\\\\";
        return;
    default:
        break;
    }

    if (value <= 0xFFFFU) {
        append_hex_escape(output, value);
    } else {
        const unsigned pair = value - 0x10000U;
        append_hex_escape(output, 0xD800U + (pair >> 10U));
        append_hex_escape(output, 0xDC00U + (pair & 0x3FFU));
    }
}

} // namespace

void append_escaped(std::string& output, std::string_view utf8) {
    while (!utf8.empty()) {
        const auto run = ascii_run(utf8, plain);
        if (run != 0) {
            output.append(utf8.substr(0, run));
            utf8.remove_prefix(run);
            if (utf8.empty())
                return;
        }
        const auto decoded = decode_scalar(utf8);
        append_scalar(output, decoded.value);
        utf8.remove_prefix(decoded.bytes);
    }
}

} // namespace khaoz::worlddata::json
