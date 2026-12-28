#include "worlddata/common/base64.hpp"
#include "worlddata/common/hacl_sha256.h"
#include "worlddata/common/sha256.hpp"
#include "worlddata/tiles/byte_codec.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <charconv>
#include <cstddef>
#include <cstdint>
#include <iostream>
#include <ostream>
#include <stdexcept>
#include <string_view>
#include <system_error>
#include <vector>

#include <doctest/doctest.h>

#if defined(__APPLE__)
#include <TargetConditionals.h>
#elif defined(__linux__) && defined(__aarch64__) && !defined(__ANDROID__)
#include <sys/auxv.h>
#elif defined(_WIN32) && defined(_M_X64)
#include <intrin.h>
#elif defined(__linux__) && defined(__x86_64__) && !defined(__ANDROID__)
#include <cpuid.h>
#endif

namespace khaoz::worlddata {

struct sha256_stream_test_access {
    /// Makes the stream count bytes that nobody had to make. A multiple of 64, so none of them are held back.
    static void set_length(sha256_stream& stream, std::uint64_t length) noexcept { stream.length_ = length; }
};

} // namespace khaoz::worlddata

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

detail::sha256_backend expected_sha256_backend() {
    using enum detail::sha256_backend;
#if defined(__APPLE__) && TARGET_OS_OSX && defined(__aarch64__)
    return arm_sha2;
#elif defined(__linux__) && defined(__aarch64__) && !defined(__ANDROID__)
    const auto features = getauxval(AT_HWCAP);
    if (std::endian::native == std::endian::little && (features & HWCAP_SHA2) && (features & HWCAP_ASIMD))
        return arm_sha2;
#elif defined(_WIN32) && defined(_M_X64)
    std::array<int, 4> cpu{};
    __cpuid(cpu.data(), 0);
    if (cpu[0] >= 7) {
        __cpuid(cpu.data(), 1);
        const auto features = static_cast<unsigned>(cpu[2]);
        __cpuidex(cpu.data(), 7, 0);
        if ((features & (1U << 9U)) && (features & (1U << 19U)) && (static_cast<unsigned>(cpu[1]) & (1U << 29U)))
            return x86_sha;
    }
#elif defined(__linux__) && defined(__x86_64__) && !defined(__ANDROID__)
    unsigned eax{}, ebx{}, ecx{}, edx{};
    if (__get_cpuid(1, &eax, &ebx, &ecx, &edx) && (ecx & bit_SSSE3) && (ecx & bit_SSE4_1) &&
        __get_cpuid_count(7, 0, &eax, &ebx, &ecx, &edx) && (ebx & bit_SHA))
        return x86_sha;
#endif
    return portable;
}

std::vector<std::byte> random_bytes(std::size_t count) {
    std::vector<std::byte> bytes(count);
    std::uint32_t random = 977;
    for (auto& byte : bytes) {
        random = random * 1664525U + 1013904223U;
        byte = static_cast<std::byte>(random >> 24U);
    }
    return bytes;
}

TEST_CASE("SHA-256 preserves the raw digest bytes" * doctest::test_suite("tiles_codecs")) {
    check_digest({}, "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855");
    check_digest(hex_bytes("616263"), "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
    check_digest(hex_bytes("610062"), "59b271ae1bbcb1d31d41929817f4b16fb439eb4f31520b5ad1d5ce98920a7138");
    check_digest(hex_bytes("00017f80feff"), "a1d8748d0dbe0c9f4f6769346e7b14f8c57cbd636ef40dd40a21b96d7e78aa39");
    constexpr std::string_view two_blocks = "abcdbcdecdefdefgefghfghighijhijkijkljklmklmnlmnomnopnopq";
    check_digest(std::as_bytes(std::span(two_blocks)),
                 "248d6a61d20638b8e5c026930c3e6039a33ce45964ff2167f6ecedd419db06c1");
}

TEST_CASE("SHA-256 selects the backend supported by this processor" * doctest::test_suite("tiles_codecs")) {
    using enum detail::sha256_backend;
    const auto expected = expected_sha256_backend();
    const auto selected = detail::selected_sha256_backend();
    const char* name = selected == arm_sha2  ? "ARMv8 SHA-2"
                       : selected == x86_sha ? "x86 SHA extensions"
                                             : "portable HACL*";
    std::cout << "SHA-256 selected " << name << '\n';
    if (expected != arm_sha2)
        std::cout << "SHA-256 skipped ARMv8 SHA-2 (unavailable)\n";
    if (expected != x86_sha)
        std::cout << "SHA-256 skipped x86 SHA extensions (unavailable)\n";
    CHECK(selected == expected);
}

TEST_CASE("SHA-256 agrees with HACL for arbitrary alignment and message length" * doctest::test_suite("tiles_codecs")) {
    constexpr auto large = std::size_t{1024} * 1024;
    const auto input = random_bytes(large + 15);
    const auto check = [&](std::size_t offset, std::size_t length) {
        CAPTURE(offset);
        CAPTURE(length);
        const auto bytes = byte_span(input).subspan(offset, length);
        digest256 portable{};
        khaoz_hacl_sha256(bytes.data(), bytes.size(), portable.data(), false);
        REQUIRE(sha256(bytes) == portable);
    };
    for (std::size_t alignment = 0; alignment < 16; ++alignment) {
        for (std::size_t length = 0; length <= 300; ++length)
            check(alignment, length);
        check(alignment, large);
    }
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

TEST_CASE("SHA-256 fed in pieces gives the digest of the joined bytes" * doctest::test_suite("tiles_codecs")) {
    constexpr auto large = std::size_t{1024} * 1024;
    const auto input = random_bytes(large + 3);
    for (const auto backend : {detail::selected_sha256_backend(), detail::sha256_backend::portable}) {
        CAPTURE(static_cast<unsigned>(backend));
        for (std::size_t length = 0; length <= 200; ++length) {
            const auto bytes = byte_span(input).subspan(1, length);
            const auto whole = sha256(bytes);
            for (std::size_t split = 0; split <= length; ++split) {
                CAPTURE(length);
                CAPTURE(split);
                sha256_stream stream(backend);
                stream.append(bytes.first(split));
                stream.append(bytes.subspan(split));
                REQUIRE(stream.digest() == whole);
            }
        }

        sha256_stream single(backend);
        for (std::size_t length = 1; length <= 200; ++length) {
            CAPTURE(length);
            single.append(byte_span(input).subspan(length - 1, 1));
            REQUIRE(single.digest() == sha256(byte_span(input).first(length)));
        }

        constexpr std::array<std::size_t, 10> pieces{1, 63, 64, 65, 127, 0, 129, 31, 4093, 70001};
        const auto bytes = byte_span(input).subspan(3, large);
        sha256_stream uneven(backend);
        std::size_t done = 0;
        for (std::size_t next = 0; done < bytes.size(); ++next) {
            const auto piece = std::min(pieces[next % pieces.size()], bytes.size() - done);
            uneven.append(bytes.subspan(done, piece));
            done += piece;
            if (next == pieces.size() / 2) {
                CAPTURE(done);
                REQUIRE(uneven.digest() == sha256(bytes.first(done)));
            }
        }
        CHECK(uneven.digest() == sha256(bytes));
    }
}

TEST_CASE("SHA-256 refuses lengths that overflow its bit count" * doctest::test_suite("tiles_codecs")) {
    constexpr auto limit = std::uint64_t{1} << 61u;
    CHECK_NOTHROW(detail::check_sha256_length(limit - 1));
    CHECK_THROWS_AS(detail::check_sha256_length(limit), std::length_error);

    // A stream checks the sum of its pieces, and a refused piece changes nothing.
    constexpr std::array<std::byte, 64> block{};
    sha256_stream stream;
    sha256_stream_test_access::set_length(stream, limit - block.size());
    const auto before = stream.digest();
    CHECK_THROWS_AS(stream.append(block), std::length_error);
    CHECK(stream.digest() == before);
    CHECK_NOTHROW(stream.append(byte_span(block).first(block.size() - 1)));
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
