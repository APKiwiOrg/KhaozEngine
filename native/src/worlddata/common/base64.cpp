#include "base64.hpp"

#include <algorithm>
#include <array>
#include <stdexcept>
#include <utility>

namespace khaoz::worlddata {

namespace {

constexpr std::string_view alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
constexpr auto padding = alphabet.size();

bool is_base64_space(char value) { return value == ' ' || value == '\t' || value == '\r' || value == '\n'; }

} // namespace

bool decode_base64(std::string_view text, std::vector<std::byte>& bytes, base64_mode mode) {
    std::vector<std::byte> decoded;
    std::array<std::size_t, 4> quartet{};
    std::size_t count = 0;
    bool finished = false;
    for (char character : text) {
        if (is_base64_space(character))
            continue;

        const auto value = character == '=' ? padding : alphabet.find(character);
        if (finished || value == std::string_view::npos)
            return false;

        quartet[count++] = value;
        if (count != quartet.size())
            continue;

        const auto [first, second, third, fourth] = quartet;
        if (first == padding || second == padding || (third == padding && fourth != padding))
            return false;

        // System.Text.Json requires zero unused bits, while Convert.FromBase64String ignores them.
        if (mode == base64_mode::json_byte_array && fourth == padding &&
            (third == padding ? (second & 0x0fU) : (third & 0x03U)) != 0)
            return false;

        decoded.push_back(static_cast<std::byte>((first << 2U) | (second >> 4U)));
        if (third != padding)
            decoded.push_back(static_cast<std::byte>(((second & 0x0fU) << 4U) | (third >> 2U)));
        if (fourth != padding)
            decoded.push_back(static_cast<std::byte>(((third & 0x03U) << 6U) | fourth));
        finished = fourth == padding;
        count = 0;
    }

    if (count != 0)
        return false;
    bytes = std::move(decoded);
    return true;
}

std::string encode_base64(byte_span bytes) {
    std::string text;
    const auto groups = bytes.size() / 3 + (bytes.size() % 3 != 0);
    if (groups > text.max_size() / 4)
        throw std::length_error("Base64 output exceeds the string size limit");
    text.reserve(groups * 4);

    for (std::size_t offset = 0; offset < bytes.size();) {
        const auto remaining = bytes.size() - offset;
        const auto first = std::to_integer<unsigned>(bytes[offset]);
        const auto second = remaining >= 2 ? std::to_integer<unsigned>(bytes[offset + 1]) : 0;
        const auto third = remaining >= 3 ? std::to_integer<unsigned>(bytes[offset + 2]) : 0;

        text.push_back(alphabet[first >> 2U]);
        text.push_back(alphabet[((first & 0x03U) << 4U) | (second >> 4U)]);
        text.push_back(remaining >= 2 ? alphabet[((second & 0x0fU) << 2U) | (third >> 6U)] : '=');
        text.push_back(remaining >= 3 ? alphabet[third & 0x3fU] : '=');
        offset += std::min<std::size_t>(remaining, 3);
    }
    return text;
}

} // namespace khaoz::worlddata
