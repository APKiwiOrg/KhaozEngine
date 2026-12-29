#include "jpeg_scans.hpp"
#include "khaoz/khaoz_image.h"
#include "test_player_jpeg.hpp"
#include "visual_decode.hpp"
#include "visual_decode_memory.hpp"

#include <array>
#include <cstdint>
#include <doctest/doctest.h>
#include <limits>
#include <span>
#include <vector>

TEST_SUITE_BEGIN("image");

namespace {

constexpr std::array<uint8_t, 70> png{
    137, 80, 78, 71,  13, 10,  26,  10,  0,   0,   0, 13, 73, 72, 68, 82, 0,  0,   0,   1,  0,   0,   0,  1,
    8,   6,  0,  0,   0,  31,  21,  196, 137, 0,   0, 0,  13, 73, 68, 65, 84, 120, 156, 99, 224, 22,  83, 212,
    1,   0,  0,  225, 0,  111, 208, 143, 46,  181, 0, 0,  0,  0,  73, 69, 78, 68,  174, 66, 96,  130,
};

constexpr std::array<uint8_t, 62> top_down_bmp{
    'B', 'M', 62, 0, 0, 0, 0, 0, 0, 0, 54, 0, 0, 0, 40, 0, 0, 0, 1, 0, 0, 0, 254, 255, 255, 255, 1, 0, 24,  0, 0,
    0,   0,   0,  8, 0, 0, 0, 0, 0, 0, 0,  0, 0, 0, 0,  0, 0, 0, 0, 0, 0, 0, 0,   0,   0,   255, 0, 0, 255, 0, 0,
};

khaoz_image_info result_record() {
    khaoz_image_info info{};
    info.struct_size = sizeof(info);
    info.version = KHAOZ_IMAGE_RECORD_VERSION;
    return info;
}

khaoz_image_limits unrestricted() {
    khaoz_image_limits limits{};
    limits.struct_size = sizeof(limits);
    limits.version = KHAOZ_IMAGE_RECORD_VERSION;
    limits.admission = KHAOZ_IMAGE_LEGACY_UNRESTRICTED;
    limits.expected_width = 1;
    limits.expected_height = 1;
    return limits;
}

// A progressive JPEG of one grey sample whose scans all carry zero coefficients.
std::vector<uint8_t> progressive_jpeg(size_t scans, std::span<const uint8_t> comment = {}) {
    std::vector<uint8_t> jpeg{0xFF, 0xD8};
    const auto segment = [&](uint8_t marker, std::span<const uint8_t> payload) {
        const size_t length = payload.size() + 2;
        jpeg.insert(jpeg.end(), {0xFF, marker, static_cast<uint8_t>(length >> 8U), static_cast<uint8_t>(length)});
        jpeg.insert(jpeg.end(), payload.begin(), payload.end());
    };
    if (!comment.empty())
        segment(0xFE, comment);
    std::array<uint8_t, 65> quantization{};
    quantization.fill(1);
    quantization[0] = 0;
    segment(0xDB, quantization);
    segment(0xC2, std::array<uint8_t, 9>{8, 0, 1, 0, 1, 1, 1, 0x11, 0});
    std::array<uint8_t, 18> huffman{0, 1};
    segment(0xC4, huffman);
    huffman[0] = 0x10;
    segment(0xC4, huffman);
    for (size_t scan = 0; scan < scans; ++scan) {
        segment(0xDA, std::array<uint8_t, 6>{1, 1, 0, 0, 0, 0});
        jpeg.insert(jpeg.end(), {0, 0, 0xFF});
    }
    jpeg.insert(jpeg.end(), {0xFF, 0xD9});
    return jpeg;
}

khaoz_status decode_one_pixel(const std::vector<uint8_t>& encoded, khaoz_image_info& info) {
    const auto limits = unrestricted();
    std::array<uint8_t, 4> output{};
    return khaoz_image_visual_decode(encoded.data(), encoded.size(), &limits, output.data(), output.size(), &info);
}

} // namespace

TEST_CASE("JPEG fixed workspace fits the bounded decode allowance" * doctest::test_suite("image_jpeg_workspace")) {
    CHECK(khaoz::image::jpeg_workspace_bytes() <= KHAOZ_IMAGE_JPEG_WORKSPACE_BYTES);
}

TEST_CASE("Image probe stops before PNG pixel data") {
    constexpr size_t length_through_idat_header = 41;
    auto info = result_record();
    REQUIRE(khaoz_image_visual_probe(png.data(), length_through_idat_header, &info) == KHAOZ_OK);
    CHECK(info.width == 1);
    CHECK(info.height == 1);
    CHECK(info.rgba_bytes == 4);

    auto limits = unrestricted();
    std::array<uint8_t, 4> output{9, 9, 9, 9};
    const auto untouched = output;
    CHECK(khaoz_image_visual_decode(png.data(), length_through_idat_header, &limits, output.data(), output.size(),
                                    &info) == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(info.reason == KHAOZ_IMAGE_REASON_MALFORMED);
    CHECK(output == untouched);
    REQUIRE(khaoz_image_visual_decode(png.data(), png.size(), &limits, output.data(), output.size(), &info) ==
            KHAOZ_OK);
    const std::array<uint8_t, 4> expected{11, 22, 33, 44};
    CHECK(output == expected);
}

TEST_CASE("A JPEG decodes up to the scan limit and is refused above it") {
    using khaoz::image::max_jpeg_scans;
    auto info = result_record();
    CHECK(decode_one_pixel(progressive_jpeg(max_jpeg_scans), info) == KHAOZ_OK);

    CHECK(decode_one_pixel(progressive_jpeg(max_jpeg_scans + 1), info) == KHAOZ_ERROR_UNSUPPORTED);
    CHECK(info.reason == KHAOZ_IMAGE_REASON_UNSUPPORTED);

    auto filled = progressive_jpeg(max_jpeg_scans + 1);
    filled.insert(filled.begin(), 3, 0xFF);
    CHECK(decode_one_pixel(filled, info) == KHAOZ_ERROR_UNSUPPORTED);
}

TEST_CASE("Scan markers in a JPEG comment or after its end are data") {
    std::vector<uint8_t> markers;
    for (size_t index = 0; index <= khaoz::image::max_jpeg_scans; ++index)
        markers.insert(markers.end(), {0xFF, 0xDA});
    auto jpeg = progressive_jpeg(1, markers);
    jpeg.insert(jpeg.end(), markers.begin(), markers.end());
    auto info = result_record();
    CHECK(decode_one_pixel(jpeg, info) == KHAOZ_OK);
}

TEST_CASE("Top-down BMP decode rejects truncated rows after a successful probe") {
    const size_t truncated_size = top_down_bmp.size() - 1;
    auto info = result_record();
    REQUIRE(khaoz_image_visual_probe(top_down_bmp.data(), truncated_size, &info) == KHAOZ_OK);
    CHECK(info.width == 1);
    CHECK(info.height == 2);
    std::array<uint8_t, 8> output{9, 9, 9, 9, 9, 9, 9, 9};
    const auto untouched = output;
    auto limits = unrestricted();
    limits.expected_height = 2;
    CHECK(khaoz_image_visual_decode(top_down_bmp.data(), truncated_size, &limits, output.data(), output.size(),
                                    &info) == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(info.reason == KHAOZ_IMAGE_REASON_MALFORMED);
    CHECK(output == untouched);
    CHECK(khaoz_image_visual_decode(top_down_bmp.data(), top_down_bmp.size(), &limits, output.data(), output.size(),
                                    &info) == KHAOZ_OK);
}

TEST_CASE("Top-down BMP decode charges its row copy to the caller budget") {
    auto bottom_up_bmp = top_down_bmp;
    bottom_up_bmp[22] = 2;
    bottom_up_bmp[23] = bottom_up_bmp[24] = bottom_up_bmp[25] = 0;
    auto limits = unrestricted();
    limits.expected_height = 2;
    auto info = result_record();
    std::array<uint8_t, 8> output{};
    REQUIRE(khaoz_image_visual_decode(bottom_up_bmp.data(), bottom_up_bmp.size(), &limits, output.data(), output.size(),
                                      &info) == KHAOZ_OK);
    const uint64_t bottom_up_peak = info.combined_peak_bytes;
    REQUIRE(khaoz_image_visual_decode(top_down_bmp.data(), top_down_bmp.size(), &limits, output.data(), output.size(),
                                      &info) == KHAOZ_OK);
    const uint64_t top_down_peak = info.combined_peak_bytes;
    const auto expected = output;

    output.fill(9);
    const auto untouched = output;
    limits.admission = KHAOZ_IMAGE_CALLER_BOUNDED;
    limits.max_pixels = 2;
    limits.max_peak_bytes = bottom_up_peak;
    CHECK(khaoz_image_visual_decode(top_down_bmp.data(), top_down_bmp.size(), &limits, output.data(), output.size(),
                                    &info) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
    CHECK(info.reason == KHAOZ_IMAGE_REASON_BUDGET);
    CHECK(info.required_peak_bytes > limits.max_peak_bytes);
    CHECK(output == untouched);

    limits.max_peak_bytes = top_down_peak;
    REQUIRE(khaoz_image_visual_decode(top_down_bmp.data(), top_down_bmp.size(), &limits, output.data(), output.size(),
                                      &info) == KHAOZ_OK);
    CHECK(output == expected);
}

TEST_CASE("Visual decode keeps caller bytes when dimensions or capacity do not match") {
    auto limits = unrestricted();
    auto info = result_record();
    std::array<uint8_t, 8> output{9, 9, 9, 9, 9, 9, 9, 9};
    const auto untouched = output;
    limits.expected_width = 2;
    CHECK(khaoz_image_visual_decode(png.data(), png.size(), &limits, output.data(), output.size(), &info) ==
          KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(info.reason == KHAOZ_IMAGE_REASON_MALFORMED);
    CHECK(output == untouched);

    limits.expected_width = 1;
    CHECK(khaoz_image_visual_decode(png.data(), png.size(), &limits, output.data(), 3, &info) ==
          KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
    CHECK(info.reason == KHAOZ_IMAGE_REASON_CAPACITY);
    CHECK(output == untouched);

    REQUIRE(khaoz_image_visual_decode(png.data(), png.size(), &limits, output.data(), output.size(), &info) ==
            KHAOZ_OK);
    const std::array<uint8_t, 8> expected{11, 22, 33, 44, 9, 9, 9, 9};
    CHECK(output == expected);
}

TEST_CASE("Visual decode gives a player JPEG the same pixels on every runtime") {
    auto limits = unrestricted();
    limits.expected_width = 43;
    limits.expected_height = 27;
    auto info = result_record();
    std::vector<uint8_t> rgba(size_t{43} * 27 * 4);
    REQUIRE(khaoz_image_visual_decode(khaoz::image::test::player_jpeg.data(), khaoz::image::test::player_jpeg.size(),
                                      &limits, rgba.data(), rgba.size(), &info) == KHAOZ_OK);
    uint64_t fnv1a = 0xcbf29ce484222325;
    for (const uint8_t byte : rgba) {
        fnv1a = (fnv1a ^ byte) * 0x100000001b3;
    }
    CHECK(fnv1a == 0x273d74c7f50b92dd);
}

TEST_CASE("Visual decode accounts for caller output alongside native memory") {
    auto limits = unrestricted();
    auto info = result_record();
    std::array<uint8_t, 4> output{};
    REQUIRE(khaoz_image_visual_decode(png.data(), png.size(), &limits, output.data(), output.size(), &info) ==
            KHAOZ_OK);
    const uint64_t combined = info.combined_peak_bytes;
    CHECK(combined == info.native_peak_bytes + output.size());
    const auto expected = output;

    output.fill(9);
    const auto untouched = output;
    limits.admission = KHAOZ_IMAGE_CALLER_BOUNDED;
    limits.max_pixels = 1;
    limits.max_peak_bytes = combined - 1;
    CHECK(khaoz_image_visual_decode(png.data(), png.size(), &limits, output.data(), output.size(), &info) ==
          KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
    CHECK(info.reason == KHAOZ_IMAGE_REASON_BUDGET);
    CHECK(info.required_peak_bytes == combined);
    CHECK(output == untouched);

    limits.max_peak_bytes = combined;
    REQUIRE(khaoz_image_visual_decode(png.data(), png.size(), &limits, output.data(), output.size(), &info) ==
            KHAOZ_OK);
    CHECK(output == expected);
}

TEST_CASE("Visual realloc charges both live blocks through a checked growth") {
    using khaoz::image::AllocationFailure;
    using khaoz::image::DecodeMemory;
    const uint64_t initial = 73;
    const uint64_t growth = 512;
    constexpr uint8_t marker = 42;
    uint64_t combined = 0;
    {
        DecodeMemory control(std::numeric_limits<uint64_t>::max());
        REQUIRE(control.reserve_output(4));
        auto* old = static_cast<uint8_t*>(control.allocate(initial));
        REQUIRE(old != nullptr);
        old[initial - 1] = marker;
        const auto* grown = static_cast<const uint8_t*>(control.reallocate(old, growth));
        REQUIRE(grown != nullptr);
        CHECK(grown[initial - 1] == marker);
        combined = control.combined_peak();
    }
    DecodeMemory constrained(combined - 1);
    REQUIRE(constrained.reserve_output(4));
    auto* retained = static_cast<uint8_t*>(constrained.allocate(initial));
    REQUIRE(retained != nullptr);
    retained[initial - 1] = marker;
    CHECK(constrained.reallocate(retained, growth) == nullptr);
    CHECK(constrained.failure() == AllocationFailure::limit);
    CHECK(constrained.required_peak() == combined);
    CHECK(retained[initial - 1] == marker);
}

TEST_SUITE_END();
