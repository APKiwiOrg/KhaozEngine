#include "abi/utf8.hpp"
#include "worlddata/common/base64.hpp"
#include "worlddata/json/js_escape.hpp"
#include "worlddata/json/json_writer.hpp"
#include "worlddata/json/token_reader.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <ostream>
#include <random>
#include <stdexcept>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace {
using namespace khaoz;
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::json;

struct string_read {
    std::string_view text;
    bool escaped;
    text_fault fault;
};

namespace reference {

constexpr bool one_of(char value, std::string_view set) { return set.find(value) != std::string_view::npos; }

constexpr std::string_view alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
constexpr auto padding = alphabet.size();

bool is_base64_space(char value) { return value == ' ' || value == '\t' || value == '\r' || value == '\n'; }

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

void append_scalar(std::string& output, unsigned value) {
    constexpr std::string_view blocked_ascii = "\"&'+<>`";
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

    if (value >= 0x20U && value < 0x7FU && blocked_ascii.find(static_cast<char>(value)) == std::string_view::npos) {
        output.push_back(static_cast<char>(value));
    } else if (value <= 0xFFFFU) {
        append_hex_escape(output, value);
    } else {
        const unsigned pair = value - 0x10000U;
        append_hex_escape(output, 0xD800U + (pair >> 10U));
        append_hex_escape(output, 0xDC00U + (pair & 0x3FFU));
    }
}

void append_escaped(std::string& output, std::string_view utf8) {
    while (!utf8.empty()) {
        const auto decoded = decode_scalar(utf8);
        append_scalar(output, decoded.value);
        utf8.remove_prefix(decoded.bytes);
    }
}

string_read string_token(std::string_view text_) {
    std::size_t pos_ = 0;
    bool escaped_ = false;
    text_fault fault_ = text_fault::none;
    std::string_view value_;
    const auto start = ++pos_;
    bool non_ascii = false;
    std::size_t high_end = 0;
    for (;; ++pos_) {
        if (pos_ == text_.size())
            throw read_error{};
        const auto unit = static_cast<unsigned char>(text_[pos_]);
        if (unit == '"')
            break;
        if (unit < 0x20)
            throw read_error{};
        non_ascii |= unit >= 0x80;
        if (unit != '\\')
            continue;
        escaped_ = true;
        ++pos_;
        if (pos_ == text_.size() || !one_of(text_[pos_], "\"\\/bfnrtu"))
            throw read_error{};
        if (text_[pos_] != 'u')
            continue;
        const auto digits = text_.substr(pos_ + 1, 4);
        if (digits.size() != 4 || digits.find_first_not_of("0123456789abcdefABCDEF") != std::string_view::npos)
            throw read_error{};
        if (one_of(digits[0], "dD")) {
            if (one_of(digits[1], "89abAB")) {
                if (high_end != 0)
                    fault_ = text_fault::surrogate;
                high_end = pos_ + 4;
            } else if (one_of(digits[1], "cdefCDEF")) {
                if (high_end == 0 || pos_ - high_end != 2)
                    fault_ = text_fault::surrogate;
                high_end = 0;
            }
        }
        pos_ += 4;
    }
    value_ = text_.substr(start, pos_ - start);
    if (high_end != 0)
        fault_ = text_fault::surrogate;
    if (fault_ == text_fault::none && non_ascii && !abi::valid_utf8(value_))
        fault_ = text_fault::utf8;
    return {value_, escaped_, fault_};
}

} // namespace reference

std::vector<std::byte> sample_bytes(std::uint32_t seed) {
    std::mt19937 random(seed);
    std::vector<std::byte> sample(3073);
    for (auto& byte : sample)
        byte = static_cast<std::byte>(random() & 0xffU);
    return sample;
}

void same_escape(std::string_view text) {
    std::string actual = "prefix:", expected = actual;
    append_escaped(actual, text);
    reference::append_escaped(expected, text);
    CHECK(actual == expected);
}

void same_decoding(std::string_view text) {
    for (const auto mode : {base64_mode::convert, base64_mode::json_byte_array}) {
        CAPTURE(static_cast<unsigned>(mode));
        std::vector<std::byte> actual{std::byte{0xf3}};
        std::vector<std::byte> expected{std::byte{0xf3}};
        const bool accepted = decode_base64(text, actual, mode);
        CHECK(accepted == reference::decode_base64(text, expected, mode));
        CHECK(actual == expected);
    }
}

void same_string_token(std::string_view raw) {
    string_read expected{};
    bool accepts = true;
    try {
        expected = reference::string_token(raw);
    } catch (const read_error&) {
        accepts = false;
    }

    token_reader reader(raw);
    if (!accepts) {
        CHECK_THROWS_AS(static_cast<void>(reader.read()), read_error);
        return;
    }
    REQUIRE(reader.read() == token::string);
    CHECK(reader.text() == expected.text);
    CHECK(reader.escaped() == expected.escaped);
    CHECK(reader.fault() == expected.fault);
}

} // namespace

TEST_SUITE("worlddata_json") {
    TEST_CASE("EscapedRunsMatchScalarEscaping") {
        for (std::size_t length = 0; length <= 70; ++length) {
            CAPTURE(length);
            const std::string plain(length, 'a');
            same_escape(plain);
            for (std::size_t i = 0; i <= length; ++i) {
                CAPTURE(i);
                for (const std::string_view fragment : {"+", "\\", "\t", "\xc3\xa9", "\xf0\x9f\x98\x80", "\xe2\x80"}) {
                    auto text = plain;
                    text.insert(i, fragment);
                    same_escape(text);
                }
            }
        }
        std::string all_bytes;
        for (unsigned byte = 0; byte <= 255U; ++byte) {
            CAPTURE(byte);
            const char unit = static_cast<char>(byte);
            same_escape(std::string(31, 'r') + unit + std::string(17, 's'));
            all_bytes.push_back(unit);
        }
        same_escape(all_bytes);
    }

    TEST_CASE("UnescapedTakesEveryEscapeOutOfRawText") {
        using namespace std::string_view_literals;
        struct row {
            std::string_view raw;
            std::string_view text;
        };
        constexpr std::array rows{
            row{""sv, ""sv},
            row{"no escape \xc3\xa9 here"sv, "no escape \xc3\xa9 here"sv},
            row{R"(\")"sv, "\""sv},
            row{R"(\\)"sv, "\\"sv},
            row{R"(\/)"sv, "/"sv},
            row{R"(\b)"sv, "\b"sv},
            row{R"(\f)"sv, "\f"sv},
            row{R"(\n)"sv, "\n"sv},
            row{R"(\r)"sv, "\r"sv},
            row{R"(\t)"sv, "\t"sv},
            row{R"(\u0000)"sv, "\0"sv},
            row{R"(\u007f)"sv, "\x7f"sv},
            row{R"(\u0080)"sv, "\xc2\x80"sv},
            row{R"(\u07FF)"sv, "\xdf\xbf"sv},
            row{R"(\u0800)"sv, "\xe0\xa0\x80"sv},
            row{R"(\uffff)"sv, "\xef\xbf\xbf"sv},
            row{R"(\uD83D\uDE00)"sv, "\xf0\x9f\x98\x80"sv},
            row{R"(\udbff\udfff)"sv, "\xf4\x8f\xbf\xbf"sv},
            row{R"(a\\nb\u0041\uD800\uDC00z)"sv, "a\\nbA\xf0\x90\x80\x80z"sv},
        };
        for (const auto& [raw, text] : rows) {
            CAPTURE(raw);
            CHECK(unescaped(raw) == text);
        }
    }

    TEST_CASE("Base64EncodingAndJsonValuesMatchScalarEncoding") {
        auto sample = sample_bytes(51298);
        const auto check = [](byte_span bytes) {
            CAPTURE(bytes.size());
            const auto expected = reference::encode_base64(bytes);
            CHECK(encode_base64(bytes) == expected);
            std::string escaped;
            append_escaped(escaped, expected);
            const auto json = writer::write({}, [bytes](writer& output) {
                output.begin_array();
                output.value(true);
                output.base64_value(bytes);
                output.base64_value(bytes, base64_form::string);
                output.end_array();
            });
            std::string expected_json = "[true,\"";
            expected_json += expected;
            expected_json += "\",\"";
            expected_json += escaped;
            expected_json += "\"]";
            CHECK(json == expected_json);
        };
        for (std::size_t length = 0; length <= 200; ++length)
            check(byte_span(sample).first(length));
        check(sample);
        constexpr std::array pluses{std::byte{0xfb}, std::byte{0xef}, std::byte{0xbe}};
        check(pluses);
        for (unsigned byte = 0; byte <= 255U; ++byte)
            sample[byte] = static_cast<std::byte>(byte);
        check(byte_span(sample).first(256));
    }

    TEST_CASE("Base64GroupsMatchScalarDecodingInBothModes") {
        const auto bytes = sample_bytes(24671);
        same_decoding(reference::encode_base64(bytes));
        for (std::size_t length = 0; length <= 70; ++length) {
            CAPTURE(length);
            const auto encoded = reference::encode_base64(byte_span(bytes).first(length));
            same_decoding(encoded);
            for (std::size_t i = 0; i < encoded.size(); ++i) {
                CAPTURE(i);
                for (const char changed : {'!', '=', ' ', static_cast<char>(0xff)}) {
                    auto text = encoded;
                    text[i] = changed;
                    same_decoding(text);
                }
            }
            for (std::size_t i = 0; i <= encoded.size(); ++i) {
                auto text = encoded;
                text.insert(i, " \t\r\n");
                same_decoding(text);
            }
        }
        for (const auto nonzero_unused_bits : {"AB==", "AAB="})
            same_decoding(nonzero_unused_bits);
        for (unsigned byte = 0; byte <= 255U; ++byte) {
            std::string text(64, 'A');
            text.back() = static_cast<char>(byte);
            same_decoding(text);
        }
    }

    TEST_CASE("JsonStringRunsMatchScalarTokenReading") {
        for (std::size_t length = 0; length <= 70; ++length) {
            CAPTURE(length);
            auto quoted = '"' + std::string(length, 'a') + '"';
            same_string_token(quoted);
            same_string_token(std::string_view(quoted).substr(0, quoted.size() - 1));
            for (std::size_t i = 1; i < quoted.size(); ++i) {
                CAPTURE(i);
                for (const std::string_view fragment : {"\\n", "\\uD83D\\uDE00", "\\uD800", "\\uDC00", "\\uX123", "\\x",
                                                        "\xc3\xa9", "\xe2\x80", "\n", "\""}) {
                    auto text = quoted;
                    text.insert(i, fragment);
                    same_string_token(text);
                }
            }
        }
        for (unsigned byte = 0; byte <= 255U; ++byte) {
            CAPTURE(byte);
            same_string_token('"' + std::string(31, 'r') + static_cast<char>(byte) + std::string(17, 's') + '"');
        }
    }
}
