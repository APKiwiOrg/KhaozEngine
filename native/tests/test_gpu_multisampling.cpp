#include <doctest/doctest.h>

#include "gpu/abi_u32.hpp"
#include "gpu_test_device.hpp"
#include "khaoz/khaoz_gpu.h"

#include <algorithm>
#include <array>
#include <limits>
#include <span>

using namespace khaoz::gpu::test;

#if !defined(_WIN32)
#include "gpu_wait_control.hpp"
#endif

TEST_SUITE("GpuDevice") {
    TEST_CASE("MultisampledTextureArraysAreRefusedAtAdmission") {
        using khaoz::gpu::abi_u32;
        auto request = headless_request();
        request.validation = KHAOZ_GPU_VALIDATION_SYNC;
        headless gpu(request);
        khaoz_gpu_device_info_v3 caps{};
        caps.size = sizeof(caps);
        caps.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        ok(khaoz_gpu_device_describe_v3(gpu.id, &caps, nullptr));
        const auto multisampling = caps.sample_count_mask & ~1u;
        REQUIRE(multisampling != 0);
        const auto samples = multisampling & (0u - multisampling);
        khaoz_gpu_texture_desc desc{sizeof(desc),
                                    KHAOZ_GPU_DESCRIPTOR_VERSION,
                                    4,
                                    4,
                                    1,
                                    1,
                                    KHAOZ_GPU_FORMAT_RGBA8_UNORM,
                                    KHAOZ_GPU_TEXTURE_RENDER_TARGET,
                                    samples,
                                    0};
        CHECK(gpu.texture(desc) != 0);
        SUBCASE("Implicit array") { desc.array_layers = 2; }
        SUBCASE("Explicit one-layer array") { desc.is_array = 1; }
        khaoz_gpu_handle rejected{};
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_texture_create(gpu.id, &desc, &rejected, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_RANGE));
        CHECK(rejected == 0);
        gpu.verify_and_close();
    }

    TEST_CASE("ResolveRejectsSingleSampleSourceForBothStoreActions") {
        auto settings = headless_request();
        settings.validation = KHAOZ_GPU_VALIDATION_SYNC;
        headless device(settings);
        const khaoz_gpu_texture_desc texture{sizeof(texture),
                                             KHAOZ_GPU_DESCRIPTOR_VERSION,
                                             4,
                                             4,
                                             1,
                                             1,
                                             KHAOZ_GPU_FORMAT_RGBA8_UNORM,
                                             KHAOZ_GPU_TEXTURE_RENDER_TARGET,
                                             1,
                                             0};
        const auto source = device.texture(texture);
        const auto destination = device.texture(texture);
        const auto commands = device.recording();
        for (const auto preserve : {0u, 1u}) {
            const khaoz_gpu_texture_resolve_desc request{sizeof(request), KHAOZ_GPU_DESCRIPTOR_VERSION, source,
                                                         destination, preserve};
            khaoz_gpu_refusal refusal{};
            CHECK(khaoz_gpu_commands_resolve_texture(device.id, commands, &request, &refusal) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.reason == khaoz::gpu::abi_u32(KHAOZ_GPU_REASON_RESOLVE_SHAPE));
            CHECK(refusal.subject == destination);
        }
        ok(khaoz_gpu_commands_end(device.id, commands, nullptr));
        device.verify_and_close();
    }

    TEST_CASE("MultisampleColorAndDepthResolvePreservesTheSource") {
        using khaoz::gpu::abi_u32;
        auto settings = headless_request();
        settings.validation = KHAOZ_GPU_VALIDATION_SYNC;
        headless device(settings);
        khaoz_gpu_device_info_v3 capabilities{};
        capabilities.size = sizeof(capabilities);
        capabilities.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        ok(khaoz_gpu_device_describe_v3(device.id, &capabilities, nullptr));
        CHECK((capabilities.features & abi_u32(KHAOZ_GPU_FEATURE_EXPLICIT_RESOLVE)) != 0);
        const auto samples = capabilities.sample_count_mask & ~1u;
        REQUIRE(samples != 0);
        const auto count = samples & (0u - samples);

        khaoz_gpu_texture_desc image{sizeof(image),
                                     KHAOZ_GPU_DESCRIPTOR_VERSION,
                                     2,
                                     2,
                                     1,
                                     1,
                                     KHAOZ_GPU_FORMAT_RGBA8_UNORM,
                                     KHAOZ_GPU_TEXTURE_RENDER_TARGET,
                                     count,
                                     0};
        const auto color = device.texture(image);
        image.format = KHAOZ_GPU_FORMAT_D32_FLOAT_S8_UINT;
        image.usage = KHAOZ_GPU_TEXTURE_DEPTH_STENCIL;
        const auto depth = device.texture(image);
        image.format = KHAOZ_GPU_FORMAT_RGBA8_UNORM;
        image.usage = KHAOZ_GPU_TEXTURE_RENDER_TARGET;
        image.sample_count = 1;
        const auto early = device.texture(image);
        const auto final = device.texture(image);
        image.usage = KHAOZ_GPU_TEXTURE_STAGING;
        const auto first_readback = device.texture(image);
        const auto second_readback = device.texture(image);
        image.sample_count = count;
        const auto declared_readback = device.texture(image);
        const khaoz_gpu_framebuffer_desc target{sizeof(target), KHAOZ_GPU_DESCRIPTOR_VERSION, &color, 1, depth};
        khaoz_gpu_handle framebuffer{};
        ok(khaoz_gpu_framebuffer_create(device.id, &target, &framebuffer, nullptr));

        const khaoz_gpu_framebuffer_desc mixed{sizeof(mixed), KHAOZ_GPU_DESCRIPTOR_VERSION, &early, 1, depth};
        khaoz_gpu_handle rejected{};
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_framebuffer_create(device.id, &mixed, &rejected, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_FRAMEBUFFER_SHAPE));
        CHECK(refusal.subject == depth);
        CHECK(refusal.binding == std::numeric_limits<uint32_t>::max());

        const auto commands = device.recording();
        ok(khaoz_gpu_commands_set_framebuffer(device.id, commands, framebuffer, nullptr, nullptr));
        const khaoz_gpu_color_clear_desc clear{sizeof(clear), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 1, 0, 1, 1};
        ok(khaoz_gpu_commands_clear_color(device.id, commands, &clear, nullptr));
        ok(khaoz_gpu_commands_clear_depth(device.id, commands, 0.5f, nullptr));
        CHECK(khaoz_gpu_commands_copy_texture(device.id, commands, color, first_readback, nullptr, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_MULTISAMPLED_TRANSFER_IMAGE));
        CHECK(refusal.subject == color);
        const khaoz_gpu_texture_copy_desc missing{sizeof(missing), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0, 1, 0, 2, 2};
        CHECK(khaoz_gpu_commands_copy_texture(device.id, commands, color, first_readback, &missing, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_RANGE));
        CHECK(refusal.subject == first_readback);
        const khaoz_gpu_texture_region whole{sizeof(whole), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0, 0, 0, 2, 2};
        constexpr std::array<uint8_t, 16> texels{};
        CHECK(khaoz_gpu_texture_update(device.id, color, &whole, texels.data(), 8, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_UPLOAD_DATA));
        CHECK(khaoz_gpu_texture_update(device.id, color, &whole, texels.data(), sizeof(texels), &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_MULTISAMPLED_TRANSFER_IMAGE));
        khaoz_gpu_texture_resolve_desc resolve{sizeof(resolve), KHAOZ_GPU_DESCRIPTOR_VERSION, color, early, 1};
        ok(khaoz_gpu_commands_resolve_texture(device.id, commands, &resolve, nullptr));
        resolve.destination = final;
        resolve.preserve_source = 0;
        ok(khaoz_gpu_commands_resolve_texture(device.id, commands, &resolve, nullptr));
        ok(khaoz_gpu_commands_copy_texture(device.id, commands, early, first_readback, nullptr, nullptr));
        ok(khaoz_gpu_commands_copy_texture(device.id, commands, final, second_readback, nullptr, nullptr));
        ok(khaoz_gpu_commands_copy_texture(device.id, commands, second_readback, declared_readback, nullptr, nullptr));
        const khaoz_gpu_texture_copy_desc whole_plane{
            sizeof(whole_plane), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0, 0, 0, 2, 2};
        ok(khaoz_gpu_commands_copy_texture(device.id, commands, declared_readback, first_readback, &whole_plane,
                                           nullptr));
        ok(khaoz_gpu_commands_end(device.id, commands, nullptr));
        ok(khaoz_gpu_submit(device.id, commands, nullptr, 0, nullptr));

        uint32_t completed{};
        ok(khaoz_gpu_device_wait(device.id, forever, &completed, nullptr));
        REQUIRE(completed == 1);
        constexpr std::array<uint8_t, 16> expected{255, 0, 255, 255, 255, 0, 255, 255,
                                                   255, 0, 255, 255, 255, 0, 255, 255};
        for (auto readback : {first_readback, second_readback}) {
            khaoz_gpu_texture_mapping mapped{};
            ok(khaoz_gpu_texture_try_map(device.id, readback, 0, abi_u32(KHAOZ_GPU_MAP_READ), &mapped, nullptr));
            REQUIRE(mapped.data != nullptr);
            CHECK(std::ranges::equal(std::span(static_cast<const uint8_t*>(mapped.data), expected.size()), expected));
            ok(khaoz_gpu_texture_unmap(device.id, readback, nullptr));
        }
        device.verify_and_close();
    }
}

#if !defined(_WIN32)
TEST_SUITE("GpuWait") {
    TEST_CASE("ShadowMapsRequireTheWorkingDepthAttachment") {
        using khaoz::gpu::abi_u32;
        const wait_control control;
        control.invoke(gpu_fixture_command::attachment_profile);
        auto request = headless_request();
        request.validation = KHAOZ_GPU_VALIDATION_SYNC;
        headless gpu(request);
        khaoz_gpu_device_info_v3 caps{};
        caps.size = sizeof(caps);
        caps.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        ok(khaoz_gpu_device_describe_v3(gpu.id, &caps, nullptr));
        const auto& shadow_color = caps.attachment_samples[abi_u32(KHAOZ_GPU_FORMAT_R32_FLOAT)];
        const auto& shadow_depth = caps.attachment_samples[abi_u32(KHAOZ_GPU_FORMAT_D32_FLOAT_S8_UINT)];
        REQUIRE((shadow_color.sampled_color & 1u) != 0);
        REQUIRE((shadow_depth.depth & 1u) == 0);
        CHECK((caps.features & abi_u32(KHAOZ_GPU_FEATURE_SHADOW_MAPS)) == 0);
        gpu.verify_and_close();
    }
}
#endif
