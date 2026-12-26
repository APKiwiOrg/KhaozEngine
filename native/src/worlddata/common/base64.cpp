#include "base64.hpp"

#include <algorithm>
#include <array>
#include <stdexcept>
#include <utility>

namespace khaoz::worlddata {

namespace {

constexpr std::string_view alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
constexpr auto padding = alphabet.size();
constexpr std::uint8_t invalid_digit = 0xff;
constexpr auto digits = [] {
    std::array<std::uint8_t, 256> table{};
    table.fill(invalid_digit);
    for (std::size_t i = 0; i < alphabet.size(); ++i)
        table[static_cast<unsigned char>(alphabet[i])] = static_cast<std::uint8_t>(i);
    return table;
}();

bool is_base64_space(char value) { return value == ' ' || value == '\t' || value == '\r' || value == '\n'; }

void decode_plain_groups(std::string_view& text, std::vector<std::byte>& decoded) {
    constexpr std::size_t groups_per_batch = 256;
    std::array<std::byte, groups_per_batch * 3> batch{};
    while (text.size() >= 4) {
        const auto limit = std::min(text.size() / 4, groups_per_batch);
        std::size_t group = 0;
        for (; group < limit; ++group) {
            const auto* input = text.data() + group * 4;
            const unsigned first = digits[static_cast<unsigned char>(input[0])];
            const unsigned second = digits[static_cast<unsigned char>(input[1])];
            const unsigned third = digits[static_cast<unsigned char>(input[2])];
            const unsigned fourth = digits[static_cast<unsigned char>(input[3])];
            if ((first | second | third | fourth) == invalid_digit)
                break;
            auto* output = batch.data() + group * 3;
            output[0] = static_cast<std::byte>((first << 2U) | (second >> 4U));
            output[1] = static_cast<std::byte>(((second & 0x0fU) << 4U) | (third >> 2U));
            output[2] = static_cast<std::byte>(((third & 0x03U) << 6U) | fourth);
        }
        decoded.insert(decoded.end(), batch.begin(), batch.begin() + static_cast<std::ptrdiff_t>(group * 3));
        text.remove_prefix(group * 4);
        if (group != limit)
            return;
    }
}

} // namespace

bool decode_base64(std::string_view text, std::vector<std::byte>& bytes, base64_mode mode) {
    std::vector<std::byte> decoded;
    decode_plain_groups(text, decoded);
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

void append_base64(std::string& text, byte_span bytes) {
    const auto groups = bytes.size() / 3 + (bytes.size() % 3 != 0);
    const auto offset = text.size();
    if (groups > (text.max_size() - offset) / 4)
        throw std::length_error("Base64 output exceeds the string size limit");
    text.resize(offset + groups * 4);

    char* output = text.data() + offset;
    const auto tail = bytes.size() % 3;
    for (std::size_t i = 0; i < bytes.size() - tail; i += 3, output += 4) {
        const auto first = std::to_integer<unsigned>(bytes[i]);
        const auto second = std::to_integer<unsigned>(bytes[i + 1]);
        const auto third = std::to_integer<unsigned>(bytes[i + 2]);
        output[0] = alphabet[first >> 2U];
        output[1] = alphabet[((first & 0x03U) << 4U) | (second >> 4U)];
        output[2] = alphabet[((second & 0x0fU) << 2U) | (third >> 6U)];
        output[3] = alphabet[third & 0x3fU];
    }
    if (tail != 0) {
        const auto first = std::to_integer<unsigned>(bytes[bytes.size() - tail]);
        const auto second = tail == 2 ? std::to_integer<unsigned>(bytes.back()) : 0;
        output[0] = alphabet[first >> 2U];
        output[1] = alphabet[((first & 0x03U) << 4U) | (second >> 4U)];
        output[2] = tail == 2 ? alphabet[(second & 0x0fU) << 2U] : '=';
        output[3] = '=';
    }
}

std::string encode_base64(byte_span bytes) {
    std::string text;
    append_base64(text, bytes);
    return text;
}

} // namespace khaoz::worlddata
