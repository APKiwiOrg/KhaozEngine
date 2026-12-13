#include "worlddata/common/base64.hpp"
#include "worlddata/common/hacl_sha256.h"
#include "worlddata/common/sha256.hpp"
#include "worlddata/tiles/byte_codec.hpp"

#include <algorithm>
#include <array>
#include <charconv>
#include <cstddef>
#include <cstdint>
#include <ostream>
#include <stdexcept>
#include <string_view>
#include <system_error>
#include <vector>

#include <doctest/doctest.h>

namespace {

using namespace khaoz::worlddata;

std::vector<std::byte> hex_bytes(std::string_view text) {
    std::vector<std::byte> bytes;
    for (std::size_t i = 0; i < text.size(); i += 2) {
        unsigned value{};
        const auto end = text.data() + i + 2;
        const auto parsed = std::from_chars(text.data() + i, end, value, 16);
        REQUIRE(parsed.ec == std::errc{});
        REQUIRE(parsed.ptr == end);
        bytes.push_back(static_cast<std::byte>(value));
    }
    return bytes;
}

void check_digest(byte_span bytes, std::string_view expected_hex) {
    const auto expected = hex_bytes(expected_hex);
    CAPTURE(bytes.size());
    REQUIRE(expected.size() == digest256{}.size());
    const auto digest = sha256(bytes);
    CHECK(std::equal(digest.begin(), digest.end(), expected.begin(), expected.end()));

    digest256 block_digest{};
    khaoz_hacl_sha256(bytes.data(), bytes.size(), block_digest.data(), true);
    CHECK(std::equal(block_digest.begin(), block_digest.end(), expected.begin(), expected.end()));
}

TEST_CASE("SHA-256 preserves the raw digest bytes" * doctest::test_suite("tiles_codecs")) {
    check_digest({}, "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855");
    check_digest(hex_bytes("616263"), "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
    check_digest(hex_bytes("610062"), "59b271ae1bbcb1d31d41929817f4b16fb439eb4f31520b5ad1d5ce98920a7138");
    check_digest(hex_bytes("00017f80feff"), "a1d8748d0dbe0c9f4f6769346e7b14f8c57cbd636ef40dd40a21b96d7e78aa39");
}

TEST_CASE("SHA-256 finalizes across block and padding boundaries" * doctest::test_suite("tiles_codecs")) {
    struct digest_row {
        std::size_t length;
        std::string_view expected;
    };
    constexpr std::array rows{
        digest_row{55, "2900465fcb533e05a158fd2b3be0e5e3b03740d83060aa3580e0d98a96bf2384"},
        digest_row{56, "31454ff48ef36af2f08fd511bdc37d9d5855ac23e992e5ff5445cb6b7674a674"},
        digest_row{63, "5f6401b96532c36de4e65beec0409b69b1d181864c8009b7a04f43e5d56350d1"},
        digest_row{64, "94eb5de4943613fd048dc93393ab06877405faa39c11f53e9386083339833e7e"},
        digest_row{65, "fc518669b6eb4b4dd91827ecacef86689c725bd5bab888fd3b26dbb196eec954"},
        digest_row{128, "0aedd4856f8eba0963627336ad5144a9a7dbe12498e6066f0165fc97d8ddee4c"},
        digest_row{257, "08570fb3dfab53bcb3e8f4ca60b7331d9c603460a45d978226e18dd019468d07"},
    };
    std::array<std::byte, 257> input{};
    for (std::size_t i = 0; i < input.size(); ++i)
        input[i] = static_cast<std::byte>((i * 37 + 11) % 256);

    for (const auto& [length, expected] : rows)
        check_digest(byte_span(input).first(length), expected);
}

TEST_CASE("SHA-256 refuses lengths that overflow its bit count" * doctest::test_suite("tiles_codecs")) {
    constexpr auto limit = std::uint64_t{1} << 61u;
    CHECK_NOTHROW(detail::check_sha256_length(limit - 1));
    CHECK_THROWS_AS(detail::check_sha256_length(limit), std::length_error);
}

TEST_CASE("base64 decodes .NET whitespace and padding and encodes canonical text" *
          doctest::test_suite("tiles_codecs")) {
    struct base64_row {
        std::string_view text;
        std::string_view expected_hex;
        std::string_view canonical;
    };
    constexpr std::array rows{
        base64_row{"", "", ""},
        base64_row{" \t\r\n", "", ""},
        base64_row{"TQ==", "4d", "TQ=="},
        base64_row{"TWE=", "4d61", "TWE="},
        base64_row{"TWFu", "4d616e", "TWFu"},
        base64_row{"  T\tW\rF\nu  ", "4d616e", "TWFu"},
        base64_row{"T Q =\t=", "4d", "TQ=="},
        base64_row{"TWE= \t\r\n", "4d61", "TWE="},
        base64_row{"TR==", "4d", "TQ=="},
        base64_row{"TWF=", "4d61", "TWE="},
        base64_row{"AAF/gP7/", "00017f80feff", "AAF/gP7/"},
        base64_row{"TWFuTQ==", "4d616e4d", "TWFuTQ=="},
    };
    for (const auto& [text, expected_hex, canonical] : rows) {
        CAPTURE(text);
        const auto expected = hex_bytes(expected_hex);
        std::vector<std::byte> decoded{std::byte{0xff}};
        REQUIRE(decode_base64(text, decoded));
        CHECK(decoded == expected);
        CHECK(encode_base64(expected) == canonical);
    }
}

TEST_CASE("base64 refuses wrong lengths, alphabet and padding without publishing partial bytes" *
          doctest::test_suite("tiles_codecs")) {
    constexpr std::string_view invalid[]{
        "A",
        "TQ",
        "TWE",
        "TWFuTQ",
        "TQ=",
        "T=Q=",
        "TQ=A",
        "=TQ=",
        "A===",
        "====",
        "TQ===",
        "TWFuT=Q=",
        "TQ==TWFu",
        "TWE= TWFu",
        "TW-u",
        "TW_u",
        "TW\vFu",
        "TW\fFu",
        ("TW\xc2\xa0"
         "Fu"),
        {"TW\0Fu", 5},
    };
    const std::vector<std::byte> prior{std::byte{0xff}};
    for (auto text : invalid) {
        CAPTURE(text);
        auto decoded = prior;
        CHECK_FALSE(decode_base64(text, decoded));
        CHECK(decoded == prior);
    }
}

TEST_CASE("tile digest hex uses lowercase text and retains leading zeros" * doctest::test_suite("tiles_codecs")) {
    digest256 digest{};
    digest[1] = std::byte{0xab};
    digest.back() = std::byte{0x09};
    CHECK(tiles::digest_hex(digest) == "00ab000000000000000000000000000000000000000000000000000000000009");
}

TEST_CASE("tile layer decode preserves field context on refusal" * doctest::test_suite("tiles_codecs")) {
    const tiles::layer_byte_field field{"height", "regions/r_0_0.json", 0};
    const std::vector<std::byte> prior{std::byte{0xff}};
    auto decoded = prior;
    if (const auto refusal = tiles::decode_layer_base64("T=Q=", field, 2, decoded)) {
        CHECK(refusal->reason == tiles::layer_byte_error::malformed_base64);
        CHECK(refusal->field == field);
        CHECK_FALSE(refusal->actual_bytes.has_value());
    } else {
        FAIL("Expected malformed base64 refusal");
    }
    CHECK(decoded == prior);

    if (const auto refusal = tiles::decode_layer_base64("TQ==", field, 2, decoded)) {
        CHECK(refusal->reason == tiles::layer_byte_error::wrong_byte_count);
        CHECK(refusal->field == field);
        CHECK(refusal->actual_bytes == 1);
        CHECK(refusal->expected_bytes == 2);
    } else {
        FAIL("Expected wrong byte count refusal");
    }
    CHECK(decoded == prior);

    CHECK_FALSE(tiles::decode_layer_base64("TWE=", field, 2, decoded).has_value());
    CHECK(decoded == hex_bytes("4d61"));
}

} // namespace
