#include "khaoz/khaoz_image.h"

#include <array>
#include <doctest/doctest.h>
#include <vector>

TEST_SUITE_BEGIN("image_jpeg_thumbnail");

namespace {

constexpr auto frame = std::to_array<uint8_t>({0xFF, 0xC0, 0, 11, 8, 0, 1, 0, 9, 1, 1, 0x11, 0});
constexpr auto scan = std::to_array<uint8_t>({0xFF, 0xDA, 0, 8, 1, 1, 0, 0, 63, 0, 0x61, 0xBF, 0xFF, 0xD9});

std::vector<uint8_t> sequential_jpeg() {
    std::vector<uint8_t> jpeg{0xFF, 0xD8, 0xFF, 0xDB, 0, 67, 0};
    jpeg.push_back(2);
    jpeg.insert(jpeg.end(), 63, 1);
    jpeg.insert(jpeg.end(), {0xFF, 0xC4, 0, 38});
    for (const auto& table : {std::array<uint8_t, 2>{0, 3}, std::array<uint8_t, 2>{0x10, 0}}) {
        jpeg.insert(jpeg.end(), {table[0], 1});
        jpeg.insert(jpeg.end(), 15, 0);
        jpeg.push_back(table[1]);
    }
    jpeg.insert(jpeg.end(), frame.begin(), frame.end());
    jpeg.insert(jpeg.end(), scan.begin(), scan.end());
    return jpeg;
}

khaoz_image_info result_record() {
    khaoz_image_info info{};
    info.struct_size = sizeof(info);
    info.version = KHAOZ_IMAGE_RECORD_VERSION;
    return info;
}

} // namespace

TEST_CASE("JPEG thumbnail probes partial blocks and decodes DC with ties to even") {
    auto jpeg = sequential_jpeg();
    SUBCASE("Baseline sequential") {}
    SUBCASE("Extended sequential") { jpeg[jpeg.size() - scan.size() - frame.size() + 1] = 0xC1; }

    auto info = result_record();
    REQUIRE(khaoz_image_jpeg_thumbnail_probe(jpeg.data(), jpeg.size() - scan.size(), &info) == KHAOZ_OK);
    CHECK(info.width == 2);
    CHECK(info.height == 1);
    CHECK(info.rgba_bytes == 8);

    std::array<uint8_t, 9> rgba{};
    REQUIRE(khaoz_image_jpeg_thumbnail_decode(jpeg.data(), jpeg.size(), rgba.data(), rgba.size(), &info) == KHAOZ_OK);
    CHECK(info.width == 2);
    CHECK(info.height == 1);
    CHECK(info.rgba_bytes == 8);
    const std::array<uint8_t, 9> expected{130, 130, 130, 255, 128, 128, 128, 255, 0};
    CHECK(rgba == expected);
}

TEST_CASE("JPEG thumbnail keeps caller bytes and reports size on capacity refusal") {
    const auto jpeg = sequential_jpeg();
    auto info = result_record();
    std::array<uint8_t, 8> rgba{};
    rgba.fill(71);
    const auto untouched = rgba;

    CHECK(khaoz_image_jpeg_thumbnail_decode(jpeg.data(), jpeg.size(), rgba.data(), rgba.size() - 1, &info) ==
          KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
    CHECK(info.reason == KHAOZ_IMAGE_REASON_CAPACITY);
    CHECK(info.width == 2);
    CHECK(info.height == 1);
    CHECK(info.rgba_bytes == rgba.size());
    CHECK(rgba == untouched);
    REQUIRE(khaoz_image_jpeg_thumbnail_decode(jpeg.data(), jpeg.size(), rgba.data(), rgba.size(), &info) == KHAOZ_OK);
    CHECK(rgba != untouched);
}

TEST_CASE("JPEG thumbnail keeps caller bytes when the scan is incomplete") {
    const auto jpeg = sequential_jpeg();
    auto info = result_record();
    std::array<uint8_t, 8> rgba{};
    rgba.fill(71);
    const auto untouched = rgba;
    const size_t one_entropy_byte = jpeg.size() - 3;
    REQUIRE(khaoz_image_jpeg_thumbnail_probe(jpeg.data(), one_entropy_byte, &info) == KHAOZ_OK);
    CHECK(khaoz_image_jpeg_thumbnail_decode(jpeg.data(), one_entropy_byte, rgba.data(), rgba.size(), &info) ==
          KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(info.reason == KHAOZ_IMAGE_REASON_MALFORMED);
    CHECK(rgba == untouched);
    REQUIRE(khaoz_image_jpeg_thumbnail_decode(jpeg.data(), jpeg.size(), rgba.data(), rgba.size(), &info) == KHAOZ_OK);
    CHECK(rgba != untouched);
}

TEST_CASE("JPEG thumbnail distinguishes unsupported coding from invalid input") {
    auto jpeg = sequential_jpeg();
    auto info = result_record();
    REQUIRE(khaoz_image_jpeg_thumbnail_probe(jpeg.data(), jpeg.size(), &info) == KHAOZ_OK);
    jpeg[jpeg.size() - scan.size() - frame.size() + 1] = 0xC2;
    CHECK(khaoz_image_jpeg_thumbnail_probe(jpeg.data(), jpeg.size(), &info) == KHAOZ_ERROR_UNSUPPORTED);
    CHECK(info.reason == KHAOZ_IMAGE_REASON_UNSUPPORTED);
}

TEST_CASE("JPEG thumbnail probe enforces the source edge limit") {
    auto jpeg = sequential_jpeg();
    auto info = result_record();
    const size_t width = jpeg.size() - scan.size() - frame.size() + 7;
    jpeg[width] = 0x40;
    jpeg[width + 1] = 0;
    REQUIRE(khaoz_image_jpeg_thumbnail_probe(jpeg.data(), jpeg.size(), &info) == KHAOZ_OK);
    CHECK(info.width == 2048);
    jpeg[width + 1] = 1;
    CHECK(khaoz_image_jpeg_thumbnail_probe(jpeg.data(), jpeg.size(), &info) == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(info.reason == KHAOZ_IMAGE_REASON_MALFORMED);
}

TEST_SUITE_END();
