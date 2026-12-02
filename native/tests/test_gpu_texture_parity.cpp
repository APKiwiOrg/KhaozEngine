#include <doctest/doctest.h>

#include "gpu/abi_u32.hpp"
#include "gpu_test_device.hpp"
#include "khaoz/khaoz_gpu.h"

#include <algorithm>
#include <array>
#include <cstring>
#include <span>

namespace {
using namespace khaoz::gpu::test;
using khaoz::gpu::abi_u32;

constexpr auto rgba = abi_u32(KHAOZ_GPU_FORMAT_RGBA8_UNORM);
constexpr auto staging_usage = abi_u32(KHAOZ_GPU_TEXTURE_STAGING);
constexpr auto sampled_usage = abi_u32(KHAOZ_GPU_TEXTURE_SAMPLED);
constexpr auto target_usage = abi_u32(KHAOZ_GPU_TEXTURE_RENDER_TARGET);
constexpr auto mip_usage = abi_u32(KHAOZ_GPU_TEXTURE_GENERATE_MIPMAPS);
constexpr auto cube_usage = abi_u32(KHAOZ_GPU_TEXTURE_CUBEMAP);

khaoz_gpu_device_desc sync_request() {
    auto desc = headless_request();
    desc.validation = KHAOZ_GPU_VALIDATION_SYNC;
    return desc;
}

void submit(const headless& gpu, khaoz_gpu_handle commands) {
    ok(khaoz_gpu_commands_end(gpu.id, commands, nullptr));
    ok(khaoz_gpu_submit(gpu.id, commands, nullptr, 0, nullptr));
}

void check_pixel(const headless& gpu, khaoz_gpu_handle staging, const std::array<uint8_t, 4>& expected) {
    khaoz_gpu_texture_mapping mapped{};
    ok(khaoz_gpu_texture_try_map(gpu.id, staging, 0, KHAOZ_GPU_MAP_READ, &mapped, nullptr));
    REQUIRE(mapped.data != nullptr);
    CHECK(std::ranges::equal(std::span(static_cast<const uint8_t*>(mapped.data), expected.size()), expected));
    ok(khaoz_gpu_texture_unmap(gpu.id, staging, nullptr));
}

struct face_readback {
    khaoz_gpu_handle commands;
    khaoz_gpu_handle source;
    khaoz_gpu_handle staging;
    uint32_t face;
};

void copy_face(const headless& gpu, face_readback readback) {
    const khaoz_gpu_texture_copy_desc copy{sizeof(copy), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, readback.face, 0, 0, 1, 1};
    ok(khaoz_gpu_commands_copy_texture(gpu.id, readback.commands, readback.source, readback.staging, &copy, nullptr));
}

void read_depth(const headless& gpu, khaoz_gpu_pixel_format format) {
    khaoz_gpu_texture_desc desc{sizeof(desc),    KHAOZ_GPU_DESCRIPTOR_VERSION,    2, 2, 1, 1,
                                abi_u32(format), KHAOZ_GPU_TEXTURE_DEPTH_STENCIL, 1, 0};
    const auto source = gpu.texture(desc);
    const auto destination = gpu.texture(desc);
    desc.usage = staging_usage;
    const auto staging = gpu.texture(desc);

    const khaoz_gpu_texture_region region{sizeof(region), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0, 0, 0, 2, 2};
    constexpr std::array expected{0.125f, 0.25f, 0.5f, 0.75f};
    ok(khaoz_gpu_texture_update(gpu.id, source, &region, expected.data(), sizeof(expected), nullptr));
    const auto commands = gpu.recording();
    ok(khaoz_gpu_commands_copy_texture(gpu.id, commands, source, destination, nullptr, nullptr));
    ok(khaoz_gpu_commands_copy_texture(gpu.id, commands, destination, staging, nullptr, nullptr));
    submit(gpu, commands);

    khaoz_gpu_texture_mapping mapped{};
    ok(khaoz_gpu_texture_try_map(gpu.id, staging, 0, KHAOZ_GPU_MAP_READ, &mapped, nullptr));
    REQUIRE(mapped.data != nullptr);
    CHECK(mapped.row_pitch == 2 * sizeof(float));
    std::array<float, 4> observed{};
    const auto* data = static_cast<const std::byte*>(mapped.data);
    std::memcpy(observed.data(), data, 2 * sizeof(float));
    std::memcpy(observed.data() + 2, data + mapped.row_pitch, 2 * sizeof(float));
    CHECK(observed == expected);
    ok(khaoz_gpu_texture_unmap(gpu.id, staging, nullptr));
}
} // namespace

TEST_SUITE("GpuDevice") {
    TEST_CASE("DepthTransfersPreserveTheUploadedDepthPayload") {
        headless gpu(sync_request());
        SUBCASE("D32") { read_depth(gpu, KHAOZ_GPU_FORMAT_R32_FLOAT); }
        SUBCASE("D32S8") { read_depth(gpu, KHAOZ_GPU_FORMAT_D32_FLOAT_S8_UINT); }
        gpu.verify_and_close();
    }

    TEST_CASE("LayeredMipsBlitTheLastLayer") {
        headless gpu(sync_request());
        khaoz_gpu_texture_desc desc{sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, 2, 2, 2, 2,
                                    rgba,         sampled_usage | mip_usage,    1, 0};
        uint32_t last_layer = 1;
        SUBCASE("Array") {}
        SUBCASE("Cube array") {
            desc.usage |= cube_usage;
            last_layer = 11;
        }
        const auto source = gpu.texture(desc);
        const khaoz_gpu_texture_desc output{
            sizeof(output), KHAOZ_GPU_DESCRIPTOR_VERSION, 1, 1, 1, 1, rgba, staging_usage, 1, 0};
        const auto staging = gpu.texture(output);
        constexpr std::array<uint8_t, 16> pixels{13, 29, 47, 255, 13, 29, 47, 255, 13, 29, 47, 255, 13, 29, 47, 255};
        const khaoz_gpu_texture_region upload{sizeof(upload), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, last_layer, 0, 0, 2, 2};
        ok(khaoz_gpu_texture_update(gpu.id, source, &upload, pixels.data(), sizeof(pixels), nullptr));

        const auto commands = gpu.recording();
        ok(khaoz_gpu_commands_generate_mipmaps(gpu.id, commands, source, nullptr));
        const khaoz_gpu_texture_copy_desc copy{sizeof(copy), KHAOZ_GPU_DESCRIPTOR_VERSION, 1, last_layer, 0, 0, 1, 1};
        ok(khaoz_gpu_commands_copy_texture(gpu.id, commands, source, staging, &copy, nullptr));
        submit(gpu, commands);
        check_pixel(gpu, staging, {13, 29, 47, 255});
        gpu.verify_and_close();
    }

    TEST_CASE("CubeAttachmentUsesA2DViewOfFaceZero") {
        headless gpu(sync_request());
        khaoz_gpu_texture_desc desc{sizeof(desc),
                                    KHAOZ_GPU_DESCRIPTOR_VERSION,
                                    1,
                                    1,
                                    1,
                                    1,
                                    rgba,
                                    cube_usage | sampled_usage | target_usage,
                                    1,
                                    0};
        const auto image = gpu.texture(desc);
        desc.usage = staging_usage;
        const auto first = gpu.texture(desc);
        const auto last = gpu.texture(desc);
        const khaoz_gpu_framebuffer_desc target{sizeof(target), KHAOZ_GPU_DESCRIPTOR_VERSION, &image, 1, 0};
        khaoz_gpu_handle framebuffer{};
        ok(khaoz_gpu_framebuffer_create(gpu.id, &target, &framebuffer, nullptr));

        const auto commands = gpu.recording();
        ok(khaoz_gpu_commands_set_framebuffer(gpu.id, commands, framebuffer, nullptr, nullptr));
        const khaoz_gpu_color_clear_desc clear{sizeof(clear), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 1, 0, 1, 1};
        ok(khaoz_gpu_commands_clear_color(gpu.id, commands, &clear, nullptr));
        copy_face(gpu, {commands, image, first, 0});
        copy_face(gpu, {commands, image, last, 5});
        submit(gpu, commands);

        check_pixel(gpu, first, {255, 0, 255, 255});
        check_pixel(gpu, last, {});
        gpu.verify_and_close();
    }

    TEST_CASE("TextureAdmissionQueriesCombinedStorageAndSampledUsage") {
        headless gpu(sync_request());
        khaoz_gpu_texture_desc desc{sizeof(desc),
                                    KHAOZ_GPU_DESCRIPTOR_VERSION,
                                    1,
                                    1,
                                    1,
                                    1,
                                    rgba,
                                    sampled_usage | abi_u32(KHAOZ_GPU_TEXTURE_STORAGE),
                                    1,
                                    0};
        const auto image = gpu.texture(desc);
        desc.usage = staging_usage;
        const auto staging = gpu.texture(desc);
        constexpr std::array<uint8_t, 4> pixels{13, 29, 47, 255};
        const khaoz_gpu_texture_region upload{sizeof(upload), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0, 0, 0, 1, 1};
        ok(khaoz_gpu_texture_update(gpu.id, image, &upload, pixels.data(), sizeof(pixels), nullptr));

        const auto commands = gpu.recording();
        ok(khaoz_gpu_commands_copy_texture(gpu.id, commands, image, staging, nullptr, nullptr));
        submit(gpu, commands);
        check_pixel(gpu, staging, pixels);
        desc.usage = 128;
        khaoz_gpu_handle rejected{};
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_texture_create(gpu.id, &desc, &rejected, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_INVALID_ARGUMENT));
        CHECK(refusal.invalid_value == desc.usage);
        CHECK(rejected == 0);

        desc.width = 2;
        desc.usage = cube_usage;
        refusal = {};
        CHECK(khaoz_gpu_texture_create(gpu.id, &desc, &rejected, &refusal) == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_TEXTURE_FORMAT_USAGE));
        desc.usage = cube_usage | 128u;
        refusal = {};
        CHECK(khaoz_gpu_texture_create(gpu.id, &desc, &rejected, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_INVALID_ARGUMENT));
        CHECK(refusal.invalid_value == desc.usage);
        CHECK(rejected == 0);
        gpu.verify_and_close();
    }
}
