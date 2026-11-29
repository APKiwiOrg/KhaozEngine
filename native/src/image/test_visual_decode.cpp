#include "khaoz/khaoz_image.h"
#include "visual_decode_memory.hpp"

#include <array>
#include <cstdint>
#include <doctest/doctest.h>
#include <limits>

namespace {

constexpr std::array<uint8_t, 70> png{
    137, 80, 78, 71,  13, 10,  26,  10,  0,   0,   0, 13, 73, 72, 68, 82, 0,  0,   0,   1,  0,   0,   0,  1,
    8,   6,  0,  0,   0,  31,  21,  196, 137, 0,   0, 0,  13, 73, 68, 65, 84, 120, 156, 99, 224, 22,  83, 212,
    1,   0,  0,  225, 0,  111, 208, 143, 46,  181, 0, 0,  0,  0,  73, 69, 78, 68,  174, 66, 96,  130,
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

} // namespace

TEST_CASE("Image probe stops before PNG pixel data") {
    constexpr size_t length_through_idat_header = 41;
    auto info = result_record();
    REQUIRE(khaoz_image_visual_probe(png.data(), length_through_idat_header, &info) == KHAOZ_OK);
    CHECK(info.width == 1);
    CHECK(info.height == 1);
    CHECK(info.rgba_bytes == 4);
    CHECK(info.native_peak_bytes == 0);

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
