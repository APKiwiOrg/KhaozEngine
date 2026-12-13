#include "tiles_trace_rows.hpp"

#include "worlddata/tiles/byte_codec.hpp"

#include <cstddef>
#include <cstdint>
#include <fstream>
#include <iterator>
#include <span>
#include <string>
#include <string_view>
#include <vector>

#include <doctest/doctest.h>

namespace {

using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles::trace;

std::string fixture(const char* path) {
    std::ifstream stream(std::string("fixtures/tiles/") + path, std::ios::binary);
    REQUIRE(stream.is_open());
    return {std::istreambuf_iterator<char>(stream), std::istreambuf_iterator<char>()};
}

byte_span as_bytes(std::string_view text) {
    return std::as_bytes(std::span(text.data(), text.size()));
}

void word(std::string& frame, std::uint32_t value) {
    for (unsigned i = 0; i < 4; ++i)
        frame.push_back(static_cast<char>((value >> (i * 8)) & 0xff));
}

std::string protocol(const command& input) {
    REQUIRE(input.opcode == 1);
    REQUIRE(input.payload.size() == 1);
    const auto selector = std::to_integer<unsigned>(input.payload.front());
    REQUIRE(selector <= 1);
    std::string frame;
    word(frame, input.step);
    word(frame, selector == 0 ? 14 : 2);

    const auto add = [&](std::uint32_t id, field_type type, std::string_view bytes, bool present = true) {
        word(frame, id);
        frame.push_back(static_cast<char>(type));
        frame.push_back(present ? '\1' : '\0');
        word(frame, static_cast<std::uint32_t>(bytes.size()));
        frame.append(bytes);
    };
    using namespace std::string_view_literals;
    if (selector == 1) {
        add(1, field_type::boolean, "\1"sv);
        add(2, field_type::utf8, "\xc3\xa9\xf0\x90\x80\x80"sv);
        return frame;
    }

    add(1, field_type::boolean, "\0"sv);
    add(2, field_type::u32, "\1\0\0\0"sv);
    add(3, field_type::i32, "\0\0\0\0"sv);
    add(4, field_type::i32, {}, false);
    add(5, field_type::utf8, {}, false);
    add(6, field_type::utf8, {});
    add(7, field_type::raw_utf16le, "\x00\xd8"sv);
    add(8, field_type::raw_utf16le, "\xfd\xff"sv);
    add(9, field_type::f32, "\0\0\0\0"sv);
    add(10, field_type::f32, "\0\0\0\x80"sv);
    add(11, field_type::f32, "\0\0\xc0\x7f"sv);
    add(12, field_type::f64, "\0\0\0\0\0\0\xf8\x7f"sv);
    add(13, field_type::f32, "\x23\x01\xc0\x7f"sv);
    add(14, field_type::sha256, std::string(32, '\0'));
    return frame;
}

void compare_frame(const frame& expected, const std::string& actual_bytes) {
    row_reader actual(as_bytes(actual_bytes));
    CAPTURE(expected.step);
    REQUIRE(actual.word() == expected.step);
    REQUIRE(actual.count(10) == expected.fields.size());
    for (std::size_t ordinal = 0; ordinal < expected.fields.size(); ++ordinal) {
        const auto& wanted = expected.fields[ordinal];
        const auto observed = read_field(actual);
        const auto hex = [](byte_span bytes) {
            constexpr std::string_view digits = "0123456789abcdef";
            std::string text;
            for (auto unit : bytes) {
                const auto bits = std::to_integer<unsigned>(unit);
                text.push_back(digits[bits >> 4]);
                text.push_back(digits[bits & 0x0f]);
            }
            return text;
        };
        INFO("ordinal ", ordinal, ", expected field ", wanted.id, " bits ", hex(wanted.bytes),
             ", actual field ", observed.id, " bits ", hex(observed.bytes));
        REQUIRE(observed.id == wanted.id);
        REQUIRE(observed.type == wanted.type);
        REQUIRE(observed.present == wanted.present);
        REQUIRE(std::vector<std::byte>(observed.bytes.begin(), observed.bytes.end()) ==
                std::vector<std::byte>(wanted.bytes.begin(), wanted.bytes.end()));
    }
    actual.end();
}

TEST_CASE("TileWorld protocol rows match ordered fields before frame digests" * doctest::test_suite("tiles_rows")) {
    const auto trace = fixture("tiles.trace");
    const auto expected = fixture("tiles.expected");
    const auto commands = read_commands(as_bytes(trace));
    const auto rows = read_rows(as_bytes(expected));
    REQUIRE(commands.size() == 2);
    REQUIRE(rows.size() == commands.size());

    std::string frames, digests;
    for (std::size_t i = 0; i < commands.size(); ++i) {
        const auto& input = commands[i];
        REQUIRE(input.step == i + 1);
        const auto actual = protocol(input);
        REQUIRE(std::to_integer<unsigned>(input.payload.front()) == i);
        compare_frame(rows[i], actual);
        digests += "step " + std::to_string(input.step) + " " + tiles::digest_hex(sha256(as_bytes(actual))) + "\n";
        frames += actual;
    }
    const auto digest = tiles::digest_hex(sha256(as_bytes(frames)));
    CHECK(fixture("tiles.sha256") == digests + "family 1 " + digest + "\nall " + digest + "\n");
    CHECK_FALSE(fixture("format1/cases.json").empty());
}

TEST_CASE("TileWorld readers refuse corrupted framing" * doctest::test_suite("tiles_rows")) {
    auto trace = fixture("tiles.trace");
    auto expected = fixture("tiles.expected");
    SUBCASE("duplicate command step") {
        trace.at(45) = '\1';
        CHECK_THROWS_AS(read_commands(as_bytes(trace)), std::runtime_error);
    }
    SUBCASE("unknown opcode") {
        trace.at(36) = '\0';
        CHECK_THROWS_AS(read_commands(as_bytes(trace)), std::runtime_error);
    }
    SUBCASE("presence must be a single bit") {
        expected.at(45) = '\2';
        CHECK_THROWS_AS(read_rows(as_bytes(expected)), std::runtime_error);
    }
    SUBCASE("trailing data") {
        expected.push_back('\0');
        CHECK_THROWS_AS(read_rows(as_bytes(expected)), std::runtime_error);
    }
}

}
