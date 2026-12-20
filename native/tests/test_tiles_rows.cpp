#include "tiles_format_replay.hpp"
#include "tiles_trace_rows.hpp"

#include "worlddata/tiles/byte_codec.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <fstream>
#include <iterator>
#include <optional>
#include <ostream>
#include <span>
#include <string>
#include <string_view>

#include <doctest/doctest.h>

namespace {

using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles::trace;

std::string fixture(const char* path) {
    std::ifstream stream(std::string("fixtures/tiles/") + path, std::ios::binary);
    REQUIRE(stream.is_open());
    return {std::istreambuf_iterator<char>(stream), std::istreambuf_iterator<char>()};
}

byte_span as_bytes(std::string_view text) { return std::as_bytes(std::span(text.data(), text.size())); }

void word(std::string& frame, std::uint32_t value) {
    for (unsigned i = 0; i < 4; ++i)
        frame.push_back(static_cast<char>((value >> (i * 8u)) & 0xffu));
}

} // namespace

namespace khaoz::worlddata::tiles::trace {

std::string copy_bytes(byte_span bytes) {
    std::string result(bytes.size(), '\0');
    std::ranges::copy(bytes, std::as_writable_bytes(std::span{result}).begin());
    return result;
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
    const auto difference = first_difference(expected, as_bytes(actual_bytes));
    if (!difference)
        return;

    const auto describe = [](const std::optional<field>& value) {
        if (!value)
            return std::string("no field");
        return "field " + std::to_string(value->id) + "/type " + std::to_string(static_cast<unsigned>(value->type)) +
               "/presence " + std::to_string(value->present) + "/bits " + field_bits(value->bytes);
    };
    if (difference->kind == difference_kind::step)
        FAIL("expected step ", expected.step, ", got ", difference->step);
    std::string kind = "different field";
    if (difference->kind == difference_kind::missing_field)
        kind = "missing field";
    if (difference->kind == difference_kind::extra_field)
        kind = "extra field";
    FAIL(kind, " at step ", difference->step, ", ordinal ", difference->ordinal, ", expected ",
         describe(difference->expected), ", got ", describe(difference->actual));
}

} // namespace khaoz::worlddata::tiles::trace

namespace {

TEST_CASE("TileWorld protocol rows match ordered fields before frame digests" * doctest::test_suite("tiles_rows")) {
    const auto trace = fixture("tiles.trace");
    const auto expected = fixture("tiles.expected");
    const auto commands = read_commands(as_bytes(trace));
    const auto rows = read_rows(as_bytes(expected));
    REQUIRE(std::ranges::count(commands, 1U, &command::opcode) == 2);
    REQUIRE(commands.size() >= 2);
    REQUIRE(rows.size() == commands.size());

    std::string frames, digests;
    for (std::size_t i = 0; i < 2; ++i) {
        const auto& input = commands[i];
        REQUIRE(input.step == i + 1);
        const auto actual = protocol(input);
        REQUIRE(std::to_integer<unsigned>(input.payload.front()) == i);
        compare_frame(rows[i], actual);
        digests += "step " + std::to_string(input.step) + " " + tiles::digest_hex(sha256(as_bytes(actual))) + "\n";
        frames += actual;
    }
    const auto digest = tiles::digest_hex(sha256(as_bytes(frames)));
    const auto golden = fixture("tiles.sha256");
    CHECK(golden.starts_with(digests));
    CHECK(golden.find("\nfamily 1 " + digest + "\n") != std::string::npos);
    CHECK_FALSE(fixture("format1/cases.json").empty());
}

TEST_CASE("TileWorld readers refuse corrupted framing" * doctest::test_suite("tiles_rows")) {
    auto trace = fixture("tiles.trace");
    auto expected = fixture("tiles.expected");
    SUBCASE("residencyCanonical requires exactly two strings") {
        for (std::string_view invalid : {R"(["original","edited","extra"])", R"(["original"])", R"(["original",null])",
                                         R"([null,"edited"])", R"({"original":"A","edited":"B"})"}) {
            CAPTURE(invalid);
            const bool parsed = json::reader::read(invalid, [](const auto&, json::node values) {
                CHECK_THROWS_AS(read_residency_inputs(values), std::runtime_error);
            });
            REQUIRE(parsed);
        }
    }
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
        const auto rows = read_rows(as_bytes(expected));
        REQUIRE(rows.size() >= 2);
        const auto& row = rows.front();
        auto frame_bytes = copy_bytes(row.bytes);
        frame_bytes.push_back('\0');
        CHECK_THROWS_AS(first_difference(row, as_bytes(frame_bytes)), std::runtime_error);

        expected.push_back('\0');
        CHECK_THROWS_AS(read_rows(as_bytes(expected)), std::runtime_error);
    }
    SUBCASE("missing middle field identifies both sides of the first discontinuity") {
        const auto rows = read_rows(as_bytes(expected));
        REQUIRE(rows.size() >= 2);
        const auto& frame = rows[0];
        REQUIRE(frame.fields.size() == 14);
        const auto payload = frame.fields[6].bytes;
        auto shortened = copy_bytes(frame.bytes);
        shortened.erase(static_cast<std::size_t>(payload.data() - frame.bytes.data()) - 10, 10 + payload.size());
        shortened.at(4) = static_cast<char>(frame.fields.size() - 1);

        const auto missing = first_difference(frame, as_bytes(shortened));
        if (missing && missing->expected && missing->actual) {
            CHECK(missing->kind == difference_kind::missing_field);
            CHECK(missing->step == 1);
            CHECK(missing->ordinal == 6);
            CHECK(missing->expected->id == 7);
            CHECK(missing->actual->id == 8);
            CHECK(field_bits(missing->expected->bytes) == "00d8");
            CHECK(field_bits(missing->actual->bytes) == "fdff");
        } else {
            FAIL("Expected both sides of the missing field difference");
        }
        row_reader reader(as_bytes(shortened));
        if (const auto extra = first_difference(read_frame(reader), frame.bytes)) {
            CHECK(extra->kind == difference_kind::extra_field);
            CHECK(extra->ordinal == 6);
        } else {
            FAIL("Expected an extra field difference");
        }
    }
    SUBCASE("malformed payloads retain the exact field location and bytes") {
        const auto rows = read_rows(as_bytes(expected));
        REQUIRE(rows.size() >= 2);
        REQUIRE(rows[0].fields.size() == 14);
        REQUIRE(rows[1].fields.size() == 2);
        const auto offset = [&](byte_span payload) {
            return static_cast<std::size_t>(payload.data() - as_bytes(expected).data());
        };
        const auto check = [](std::string_view bytes, field_fault fault, field_location location,
                              std::string_view bits) {
            try {
                read_rows(as_bytes(bytes));
                FAIL("Expected a malformed TileWorld field");
            } catch (const field_error& error) {
                CHECK(error.fault == fault);
                CHECK(error.location.step == location.step);
                CHECK(error.location.ordinal == location.ordinal);
                CHECK(error.location.id == location.id);
                CHECK(error.bits == bits);
            }
        };
        auto boolean = expected;
        boolean.at(offset(rows[0].fields[0].bytes)) = '\2';
        check(boolean, field_fault::invalid_boolean, {1, 0, 1}, "02");

        auto utf16 = expected;
        const auto raw = offset(rows[0].fields[6].bytes);
        utf16.at(raw - 4) = '\1';
        utf16.erase(raw + 1, 1);
        check(utf16, field_fault::odd_utf16, {1, 6, 7}, "00");

        auto utf8 = expected;
        utf8.at(offset(rows[1].fields[1].bytes)) = static_cast<char>(0xff);
        check(utf8, field_fault::invalid_utf8, {2, 1, 2}, "ffa9f0908080");
    }
    SUBCASE("row comparison reports a decoded mismatch before a later parse error") {
        const auto rows = read_rows(as_bytes(expected));
        const auto commands = read_commands(as_bytes(trace));
        REQUIRE(rows.size() >= 2);
        REQUIRE(commands.size() == rows.size());
        const auto& row = rows.front();
        REQUIRE(row.fields.size() == 14);
        auto actual = protocol(commands.front());
        const auto length = static_cast<std::size_t>(row.fields[6].bytes.data() - row.bytes.data()) - 4;
        REQUIRE(actual.at(length) == '\2');
        actual.at(length) = '\4';

        const auto mismatch = first_difference(row, as_bytes(actual));
        if (mismatch && mismatch->expected && mismatch->actual) {
            CHECK(mismatch->kind == difference_kind::changed_field);
            CHECK(mismatch->step == 1);
            CHECK(mismatch->ordinal == 6);
            CHECK(mismatch->expected->id == 7);
            CHECK(mismatch->actual->id == 7);
            CHECK(field_bits(mismatch->expected->bytes) == "00d8");
            CHECK(field_bits(mismatch->actual->bytes) == "00d80800");
        } else {
            FAIL("Expected both sides of the changed field difference");
        }
    }
}

} // namespace
