#include <doctest/doctest.h>

#include "gpu/abi_u32.hpp"
#include "gpu_shader_fixture.hpp"
#include "gpu_test_device.hpp"
#include "khaoz/khaoz_gpu.h"

#include <algorithm>
#include <array>
#include <atomic>
#include <cstdlib>
#include <cstring>
#include <future>
#include <limits>
#include <span>
#include <string>
#include <string_view>
#include <utility>

using namespace khaoz::gpu::test;

TEST_SUITE("GpuAbi") {
    TEST_CASE("DeviceDescribeRejectsShortOutputWithoutWriting") {
        struct guarded_output {
            khaoz_gpu_device_info_v2 info{};
            uint32_t canary{0xcafe1234u};
        } output;
        output.info.size = sizeof(khaoz_gpu_device_info);
        output.info.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        output.info.legacy.validation_errors = 0x9876u;
        const auto before = output;
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_device_describe_v2(0, &output.info, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == khaoz::gpu::abi_u32(KHAOZ_GPU_REASON_DESCRIPTOR));
        CHECK(std::memcmp(&output, &before, sizeof(output)) == 0);
    }

    TEST_CASE("DeviceDescribeRejectsWrongOutputVersionWithoutWriting") {
        struct guarded_output {
            khaoz_gpu_device_info_v2 info{};
            uint32_t canary{0x1234cafeu};
        } output;
        output.info.size = sizeof(output.info);
        output.info.version = KHAOZ_GPU_DESCRIPTOR_VERSION + 1u;
        output.info.max_fragment_storage_buffers = 0x8765u;
        const auto before = output;
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_device_describe_v2(0, &output.info, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == khaoz::gpu::abi_u32(KHAOZ_GPU_REASON_DESCRIPTOR));
        CHECK(std::memcmp(&output, &before, sizeof(output)) == 0);
    }

    TEST_CASE("DescriptorSize") {
        alignas(khaoz_gpu_device_desc) const uint32_t size = sizeof(size);
        khaoz_gpu_handle device{};
        khaoz_gpu_refusal refusal{};
        // A truncated caller descriptor promises access only to its size field.
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
        auto* truncated = reinterpret_cast<const khaoz_gpu_device_desc*>(&size);
        CHECK(khaoz_gpu_device_create(truncated, &device, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == khaoz::gpu::abi_u32(KHAOZ_GPU_REASON_DESCRIPTOR));
        CHECK(device == 0);
    }

    TEST_CASE("DescriptorVersion") {
        khaoz_gpu_device_desc desc{};
        desc.size = sizeof(desc);
        khaoz_gpu_handle device{};
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_device_create(&desc, &device, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == khaoz::gpu::abi_u32(KHAOZ_GPU_REASON_DESCRIPTOR));
    }

    TEST_CASE("InvalidDevice") {
        khaoz_gpu_device_info info{};
        khaoz_gpu_refusal refusal{};
        constexpr khaoz_gpu_handle unknown = 123;
        CHECK(describe_device(unknown, &info, &refusal) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(refusal.subject == unknown);
        CHECK(refusal.reason == khaoz::gpu::abi_u32(KHAOZ_GPU_REASON_STALE));
    }

    TEST_CASE("LoaderUnavailable") {
        khaoz_gpu_device_desc desc{};
        desc.size = sizeof(desc);
        desc.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        khaoz_gpu_handle device{};
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_device_create(&desc, &device, &refusal) == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(refusal.reason == khaoz::gpu::abi_u32(KHAOZ_GPU_REASON_LOADER));
        CHECK(device == 0);
    }
}

TEST_SUITE("GpuDevice") {
    TEST_CASE("ResolveRequiresAnActiveRecordingBeforeCheckingAvailability") {
        headless device;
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
        const khaoz_gpu_texture_resolve_desc request{sizeof(request), KHAOZ_GPU_DESCRIPTOR_VERSION,
                                                     device.texture(texture), device.texture(texture), 0};
        khaoz_gpu_handle commands{};
        ok(khaoz_gpu_commands_create(device.id, &commands, nullptr));
        const auto require_inactive = [&] {
            khaoz_gpu_refusal refusal{};
            CHECK(khaoz_gpu_commands_resolve_texture(device.id, commands, &request, &refusal) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.reason == khaoz::gpu::abi_u32(KHAOZ_GPU_REASON_NOT_RECORDING));
            CHECK(refusal.subject == commands);
        };
        require_inactive();
        ok(khaoz_gpu_commands_begin(device.id, commands, nullptr));
        ok(khaoz_gpu_commands_end(device.id, commands, nullptr));
        require_inactive();
        device.verify_and_close();
    }

    TEST_CASE("ResolveReportsUnsupportedForBothStoreActions") {
        headless device;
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
                  KHAOZ_ERROR_UNSUPPORTED);
            CHECK(refusal.reason == khaoz::gpu::abi_u32(KHAOZ_GPU_REASON_UNSUPPORTED));
            CHECK(refusal.subject == commands);
        }
        ok(khaoz_gpu_commands_end(device.id, commands, nullptr));
        device.verify_and_close();
    }

    TEST_CASE("FramebufferClearsFlushBeforeCopyAndEnd") {
        using khaoz::gpu::abi_u32;
        auto request = headless_request();
        request.validation = abi_u32(KHAOZ_GPU_VALIDATION_SYNC);
        headless device(request);
        khaoz_gpu_texture_desc image{sizeof(image),
                                     KHAOZ_GPU_DESCRIPTOR_VERSION,
                                     2,
                                     1,
                                     1,
                                     1,
                                     abi_u32(KHAOZ_GPU_FORMAT_RGBA8_UNORM),
                                     abi_u32(KHAOZ_GPU_TEXTURE_RENDER_TARGET),
                                     1,
                                     0};
        const auto color = device.texture(image);
        const auto second_color = device.texture(image);
        image.usage = abi_u32(KHAOZ_GPU_TEXTURE_STAGING);
        const auto before_end = device.texture(image);
        const auto after_switch = device.texture(image);
        const auto after_end = device.texture(image);
        khaoz_gpu_framebuffer_desc target{sizeof(target), KHAOZ_GPU_DESCRIPTOR_VERSION, &color, 1, 0};
        khaoz_gpu_handle framebuffer{};
        ok(khaoz_gpu_framebuffer_create(device.id, &target, &framebuffer, nullptr));
        target.colors = &second_color;
        khaoz_gpu_handle second_framebuffer{};
        ok(khaoz_gpu_framebuffer_create(device.id, &target, &second_framebuffer, nullptr));
        const auto commands = device.recording();
        ok(khaoz_gpu_commands_set_framebuffer(device.id, commands, framebuffer, nullptr, nullptr));
        khaoz_gpu_color_clear_desc clear{sizeof(clear), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 1, 0, 0, 1};
        ok(khaoz_gpu_commands_clear_color(device.id, commands, &clear, nullptr));
        ok(khaoz_gpu_commands_copy_texture(device.id, commands, color, before_end, nullptr, nullptr));
        clear.red = 0;
        clear.green = 1;
        ok(khaoz_gpu_commands_clear_color(device.id, commands, &clear, nullptr));
        ok(khaoz_gpu_commands_set_framebuffer(device.id, commands, second_framebuffer, nullptr, nullptr));
        clear.green = 0;
        clear.blue = 1;
        ok(khaoz_gpu_commands_clear_color(device.id, commands, &clear, nullptr));
        ok(khaoz_gpu_resource_destroy(device.id, framebuffer, nullptr));
        ok(khaoz_gpu_commands_end(device.id, commands, nullptr));
        ok(khaoz_gpu_submit(device.id, commands, nullptr, 0, nullptr));

        const auto copy = device.recording();
        ok(khaoz_gpu_commands_copy_texture(device.id, copy, color, after_switch, nullptr, nullptr));
        ok(khaoz_gpu_commands_copy_texture(device.id, copy, second_color, after_end, nullptr, nullptr));
        ok(khaoz_gpu_commands_end(device.id, copy, nullptr));
        ok(khaoz_gpu_submit(device.id, copy, nullptr, 0, nullptr));
        uint32_t completed{};
        ok(khaoz_gpu_device_wait(device.id, forever, &completed, nullptr));
        REQUIRE(completed == 1);

        const auto verify = [&](khaoz_gpu_handle texture, const auto& expected) {
            khaoz_gpu_texture_mapping mapped{};
            ok(khaoz_gpu_texture_try_map(device.id, texture, 0, abi_u32(KHAOZ_GPU_MAP_READ), &mapped, nullptr));
            REQUIRE(mapped.data != nullptr);
            const auto observed = std::span(static_cast<const uint8_t*>(mapped.data), expected.size());
            CHECK(std::ranges::equal(observed, expected));
            ok(khaoz_gpu_texture_unmap(device.id, texture, nullptr));
        };
        verify(before_end, std::array<uint8_t, 8>{255, 0, 0, 255, 255, 0, 0, 255});
        verify(after_switch, std::array<uint8_t, 8>{0, 255, 0, 255, 0, 255, 0, 255});
        verify(after_end, std::array<uint8_t, 8>{0, 0, 255, 255, 0, 0, 255, 255});
        device.verify_and_close();
    }

    TEST_CASE("TextureSubresourceTransfer") {
        using khaoz::gpu::abi_u32;
        auto request = headless_request();
        request.validation = abi_u32(KHAOZ_GPU_VALIDATION_SYNC);
        headless device(request);
        const auto sampled = abi_u32(KHAOZ_GPU_TEXTURE_SAMPLED);
        const auto staging = abi_u32(KHAOZ_GPU_TEXTURE_STAGING);
        const auto r8 = abi_u32(KHAOZ_GPU_FORMAT_R8_UNORM);
        const khaoz_gpu_texture_desc image{sizeof(image), KHAOZ_GPU_DESCRIPTOR_VERSION, 6, 4, 2, 2, r8, sampled, 1, 1};
        const auto source = device.texture(image);
        const auto round_trip = device.texture(image);
        auto staging_desc = image;
        staging_desc.usage = staging;
        const auto planes = device.texture(staging_desc);
        const khaoz_gpu_texture_desc output{
            sizeof(output), KHAOZ_GPU_DESCRIPTOR_VERSION, 3, 2, 1, 1, r8, staging, 1, 0};
        const auto target = device.texture(output);
        const auto other = device.texture(output);

        khaoz_gpu_texture_region upload{sizeof(upload), KHAOZ_GPU_DESCRIPTOR_VERSION, 1, 0, 0, 0, 3, 2};
        const std::array<uint8_t, 6> stale{7, 8, 9, 1, 2, 3};
        const std::array<uint8_t, 6> bytes{21, 34, 55, 89, 144, 233};
        ok(khaoz_gpu_texture_update(device.id, planes, &upload, stale.data(), static_cast<uint32_t>(stale.size()),
                                    nullptr));
        upload.array_layer = 1;
        ok(khaoz_gpu_texture_update(device.id, source, &upload, stale.data(), static_cast<uint32_t>(stale.size()),
                                    nullptr));
        ok(khaoz_gpu_texture_update(device.id, source, &upload, bytes.data(), static_cast<uint32_t>(bytes.size()),
                                    nullptr));

        const auto commands = device.recording();
        khaoz_gpu_texture_copy_desc copy{sizeof(copy), KHAOZ_GPU_DESCRIPTOR_VERSION, 1, 1, 1, 1, 3, 2};
        ok(khaoz_gpu_commands_copy_texture(device.id, commands, source, planes, &copy, nullptr));
        ok(khaoz_gpu_commands_copy_texture(device.id, commands, planes, round_trip, nullptr, nullptr));
        copy.target_mip = copy.target_layer = 0;
        ok(khaoz_gpu_commands_copy_texture(device.id, commands, round_trip, target, &copy, nullptr));
        copy.source_layer = 0;
        ok(khaoz_gpu_commands_copy_texture(device.id, commands, round_trip, other, &copy, nullptr));
        ok(khaoz_gpu_resource_destroy(device.id, source, nullptr));
        ok(khaoz_gpu_commands_end(device.id, commands, nullptr));
        const auto fence = device.fence();
        ok(khaoz_gpu_submit(device.id, commands, &fence, 1, nullptr));
        uint32_t completed{};
        ok(khaoz_gpu_device_wait(device.id, forever, &completed, nullptr));
        REQUIRE(completed == 1);

        const auto verify_plane = [&](khaoz_gpu_handle resource, const auto& expected) {
            khaoz_gpu_texture_mapping mapped{};
            ok(khaoz_gpu_texture_try_map(device.id, resource, fence, abi_u32(KHAOZ_GPU_MAP_READ), &mapped, nullptr));
            REQUIRE(mapped.data != nullptr);
            REQUIRE(mapped.row_pitch >= 3);
            const auto* observed = static_cast<const uint8_t*>(mapped.data);
            for (size_t row = 0; row < 2; ++row)
                for (size_t column = 0; column < 3; ++column)
                    CHECK(observed[row * mapped.row_pitch + column] == expected[row * 3 + column]);
            ok(khaoz_gpu_texture_unmap(device.id, resource, nullptr));
        };
        verify_plane(target, bytes);
        verify_plane(other, stale);
        device.verify_and_close();
    }

    TEST_CASE("TextureCopyAllowsSizeCompatibleFormats") {
        using khaoz::gpu::abi_u32;
        auto request = headless_request();
        request.validation = abi_u32(KHAOZ_GPU_VALIDATION_SYNC);
        headless device(request);
        khaoz_gpu_texture_desc desc{sizeof(desc),
                                    KHAOZ_GPU_DESCRIPTOR_VERSION,
                                    1,
                                    1,
                                    1,
                                    1,
                                    abi_u32(KHAOZ_GPU_FORMAT_RGBA8_UNORM),
                                    abi_u32(KHAOZ_GPU_TEXTURE_SAMPLED),
                                    1,
                                    0};
        const auto source = device.texture(desc);
        desc.format = abi_u32(KHAOZ_GPU_FORMAT_R8_UNORM);
        const auto incompatible = device.texture(desc);
        desc.format = abi_u32(KHAOZ_GPU_FORMAT_BGRA8_UNORM);
        const auto compatible = device.texture(desc);
        desc.usage = abi_u32(KHAOZ_GPU_TEXTURE_STAGING);
        const auto output = device.texture(desc);

        const khaoz_gpu_texture_region upload{sizeof(upload), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0, 0, 0, 1, 1};
        const std::array<uint8_t, 4> bytes{21, 34, 55, 89};
        ok(khaoz_gpu_texture_update(device.id, source, &upload, bytes.data(), static_cast<uint32_t>(bytes.size()),
                                    nullptr));

        const auto commands = device.recording();
        const khaoz_gpu_texture_copy_desc copy{sizeof(copy), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0, 0, 0, 1, 1};
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_commands_copy_texture(device.id, commands, source, incompatible, &copy, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_RANGE));
        CHECK(refusal.subject == incompatible);
        ok(khaoz_gpu_commands_copy_texture(device.id, commands, source, compatible, &copy, nullptr));
        ok(khaoz_gpu_commands_copy_texture(device.id, commands, compatible, output, nullptr, nullptr));
        ok(khaoz_gpu_commands_end(device.id, commands, nullptr));
        ok(khaoz_gpu_submit(device.id, commands, nullptr, 0, nullptr));

        khaoz_gpu_texture_mapping mapped{};
        uint32_t completed{};
        ok(khaoz_gpu_device_wait(device.id, forever, &completed, nullptr));
        REQUIRE(completed == 1);
        ok(khaoz_gpu_texture_try_map(device.id, output, 0, abi_u32(KHAOZ_GPU_MAP_READ), &mapped, nullptr));
        REQUIRE(mapped.data != nullptr);
        CHECK(std::memcmp(mapped.data, bytes.data(), bytes.size()) == 0);
        ok(khaoz_gpu_texture_unmap(device.id, output, nullptr));
        device.verify_and_close();
    }

    TEST_CASE("ShaderProgramCreatesModulesAndRetainsDeviceOwnership") {
        using khaoz::gpu::abi_u32;
        headless device;
        headless foreign;
        const khaoz_gpu_shader_stage_desc vertex{sizeof(vertex),
                                                 KHAOZ_GPU_DESCRIPTOR_VERSION,
                                                 shader_fixture_words.data(),
                                                 "vert",
                                                 shader_fixture_bytes,
                                                 4,
                                                 0};
        khaoz_gpu_shader_stage_desc fragment = vertex;
        fragment.entry_point = "frag";
        const khaoz_gpu_shader_program_desc desc{
            sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, &vertex, &fragment, nullptr, 0};
        khaoz_gpu_handle program{};
        khaoz_gpu_refusal refusal{};
        for (const uint32_t length : {4u, 21u}) {
            fragment.spirv_bytes = length;
            CHECK(khaoz_gpu_shader_program_create(device.id, &desc, &program, &refusal) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_SPIRV_LENGTH));
            CHECK(refusal.invalid_value == length);
            CHECK(refusal.shader_stage == abi_u32(KHAOZ_GPU_SHADER_FRAGMENT));
        }

        fragment.spirv_bytes = shader_fixture_bytes;
        ok(khaoz_gpu_shader_program_create(device.id, &desc, &program, nullptr));
        REQUIRE(program != 0);
        CHECK(khaoz_gpu_resource_destroy(foreign.id, program, &refusal) == KHAOZ_ERROR_WRONG_OWNER);
        CHECK(refusal.subject == program);
        CHECK(refusal.expected_owner == foreign.id);
        CHECK(refusal.actual_owner == device.id);
        CHECK(refusal.actual_kind == abi_u32(KHAOZ_GPU_KIND_SHADER_PROGRAM));
        ok(khaoz_gpu_resource_destroy(device.id, program, nullptr));
        foreign.verify_and_close();
        device.verify_and_close();
    }

    TEST_CASE("GraphicsResourceSetWritesBufferImageAndSamplerDescriptors") {
        using khaoz::gpu::abi_u32;
        headless device;
        const auto uniform = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_UNIFORM));
        const auto storage = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_STRUCTURED_READ));
        const khaoz_gpu_texture_desc texture_desc{sizeof(texture_desc),
                                                  KHAOZ_GPU_DESCRIPTOR_VERSION,
                                                  1,
                                                  1,
                                                  1,
                                                  1,
                                                  abi_u32(KHAOZ_GPU_FORMAT_RGBA8_UNORM),
                                                  abi_u32(KHAOZ_GPU_TEXTURE_SAMPLED),
                                                  1,
                                                  0};
        const auto image = device.texture(texture_desc);
        const khaoz_gpu_sampler_desc sampler_desc{sizeof(sampler_desc),
                                                  KHAOZ_GPU_DESCRIPTOR_VERSION,
                                                  abi_u32(KHAOZ_GPU_FILTER_POINT),
                                                  abi_u32(KHAOZ_GPU_ADDRESS_CLAMP),
                                                  abi_u32(KHAOZ_GPU_ADDRESS_CLAMP),
                                                  abi_u32(KHAOZ_GPU_ADDRESS_CLAMP),
                                                  0,
                                                  0};
        khaoz_gpu_handle sampler{};
        ok(khaoz_gpu_sampler_create(device.id, &sampler_desc, &sampler, nullptr));
        constexpr auto vertex = abi_u32(KHAOZ_GPU_SHADER_VERTEX);
        constexpr auto fragment = abi_u32(KHAOZ_GPU_SHADER_FRAGMENT);
        const auto element = [](khaoz_gpu_resource_kind kind, uint32_t stages, uint32_t dynamic) {
            return khaoz_gpu_resource_layout_element{sizeof(khaoz_gpu_resource_layout_element),
                                                     KHAOZ_GPU_DESCRIPTOR_VERSION, abi_u32(kind), stages, dynamic};
        };
        const std::array elements{element(KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER, vertex, 1),
                                  element(KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_ONLY, vertex | fragment, 0),
                                  element(KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY, fragment, 0),
                                  element(KHAOZ_GPU_RESOURCE_SAMPLER, fragment, 0)};
        const khaoz_gpu_resource_layout_desc layout_desc{sizeof(layout_desc), KHAOZ_GPU_DESCRIPTOR_VERSION,
                                                         elements.data(), static_cast<uint32_t>(elements.size())};
        khaoz_gpu_handle layout{};
        ok(khaoz_gpu_resource_layout_create(device.id, &layout_desc, &layout, nullptr));
        const auto binding = [](khaoz_gpu_handle resource, uint32_t bytes) {
            return khaoz_gpu_resource_binding{sizeof(khaoz_gpu_resource_binding), KHAOZ_GPU_DESCRIPTOR_VERSION,
                                              resource, 0, bytes};
        };
        const std::array bindings{binding(uniform, 16), binding(storage, 16), binding(image, 0), binding(sampler, 0)};
        const khaoz_gpu_resource_set_desc set_desc{sizeof(set_desc), KHAOZ_GPU_DESCRIPTOR_VERSION, layout,
                                                   bindings.data(), static_cast<uint32_t>(bindings.size())};
        khaoz_gpu_handle first{};
        khaoz_gpu_handle second{};
        ok(khaoz_gpu_resource_set_create(device.id, &set_desc, &first, nullptr));
        ok(khaoz_gpu_resource_set_create(device.id, &set_desc, &second, nullptr));

        for (const auto handle : {layout, uniform, storage, image, sampler, first, second})
            ok(khaoz_gpu_resource_destroy(device.id, handle, nullptr));
        device.verify_and_close();
    }

    TEST_CASE("GraphicsLayoutRefusesWritableKinds") {
        using khaoz::gpu::abi_u32;
        headless device;
        const khaoz_gpu_resource_layout_element sampler{sizeof(sampler), KHAOZ_GPU_DESCRIPTOR_VERSION,
                                                        abi_u32(KHAOZ_GPU_RESOURCE_SAMPLER),
                                                        abi_u32(KHAOZ_GPU_SHADER_FRAGMENT), 0};
        std::array elements{sampler, sampler};
        const khaoz_gpu_resource_layout_desc desc{sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, elements.data(),
                                                  static_cast<uint32_t>(elements.size())};
        for (const auto kind :
             {KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_WRITE, KHAOZ_GPU_RESOURCE_TEXTURE_READ_WRITE}) {
            elements[1].kind = abi_u32(kind);
            khaoz_gpu_refusal refusal{};
            khaoz_gpu_handle layout{};
            CHECK(khaoz_gpu_resource_layout_create(device.id, &desc, &layout, &refusal) == KHAOZ_ERROR_UNSUPPORTED);
            CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_UNSUPPORTED));
            CHECK(refusal.invalid_value == abi_u32(kind));
            CHECK(refusal.binding == 1);
            CHECK(layout == 0);
        }
        elements[1].kind = abi_u32(KHAOZ_GPU_RESOURCE_TEXTURE_READ_WRITE);
        elements[1].dynamic_offset = 1;
        khaoz_gpu_refusal dynamic{};
        khaoz_gpu_handle rejected{};
        CHECK(khaoz_gpu_resource_layout_create(device.id, &desc, &rejected, &dynamic) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(dynamic.reason == abi_u32(KHAOZ_GPU_REASON_LAYOUT_DYNAMIC));
        CHECK(dynamic.invalid_value == abi_u32(KHAOZ_GPU_RESOURCE_TEXTURE_READ_WRITE));
        CHECK(dynamic.binding == 1);
        CHECK(rejected == 0);
        elements[1].dynamic_offset = 0;
        elements[1].kind = abi_u32(KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY);
        khaoz_gpu_handle layout{};
        ok(khaoz_gpu_resource_layout_create(device.id, &desc, &layout, nullptr));
        device.verify_and_close();
    }

    TEST_CASE("GraphicsLayoutRefusesComputeVisibility") {
        using khaoz::gpu::abi_u32;
        headless device;
        khaoz_gpu_resource_layout_element element{sizeof(element), KHAOZ_GPU_DESCRIPTOR_VERSION,
                                                  abi_u32(KHAOZ_GPU_RESOURCE_SAMPLER),
                                                  abi_u32(KHAOZ_GPU_SHADER_COMPUTE), 0};
        const khaoz_gpu_resource_layout_desc desc{sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, &element, 1};
        khaoz_gpu_refusal refusal{};
        khaoz_gpu_handle layout{};
        CHECK(khaoz_gpu_resource_layout_create(device.id, &desc, &layout, &refusal) == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_UNSUPPORTED));
        CHECK(refusal.invalid_value == abi_u32(KHAOZ_GPU_SHADER_COMPUTE));
        CHECK(layout == 0);

        element.stages = abi_u32(KHAOZ_GPU_SHADER_FRAGMENT);
        ok(khaoz_gpu_resource_layout_create(device.id, &desc, &layout, nullptr));
        device.verify_and_close();
    }

    TEST_CASE("SamplerCreation") {
        using khaoz::gpu::abi_u32;
        headless device;
        khaoz_gpu_sampler_desc desc{sizeof(desc),
                                    KHAOZ_GPU_DESCRIPTOR_VERSION,
                                    abi_u32(KHAOZ_GPU_FILTER_LINEAR),
                                    abi_u32(KHAOZ_GPU_ADDRESS_MIRROR),
                                    abi_u32(KHAOZ_GPU_ADDRESS_CLAMP),
                                    abi_u32(KHAOZ_GPU_ADDRESS_BORDER),
                                    0,
                                    0};
        khaoz_gpu_handle sampler{};
        ok(khaoz_gpu_sampler_create(device.id, &desc, &sampler, nullptr));
        ok(khaoz_gpu_resource_destroy(device.id, sampler, nullptr));
        desc.address_w = 4;
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_sampler_create(device.id, &desc, &sampler, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_SAMPLER_ADDRESS));
        CHECK(refusal.invalid_value == desc.address_w);
        desc.address_w = abi_u32(KHAOZ_GPU_ADDRESS_BORDER);
        desc.filter = 5;
        CHECK(khaoz_gpu_sampler_create(device.id, &desc, &sampler, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_SAMPLER_FILTER));
        CHECK(refusal.invalid_value == desc.filter);
        device.verify_and_close();
    }

    TEST_CASE("SelectorCanCreateAnotherDevice") {
        struct attempt {
            std::promise<khaoz_status> created;
            khaoz_status destroyed{KHAOZ_ERROR_INTERNAL};
        } nested;
        auto completed = nested.created.get_future();

        auto request = headless_request();
        request.select_adapter = [](const khaoz_gpu_adapter* adapters, uint32_t count, void* context) -> int32_t {
            auto& result = *static_cast<attempt*>(context);
            auto inner = headless_request();
            khaoz_gpu_handle id{};
            const auto status = khaoz_gpu_device_create(&inner, &id, nullptr);
            if (status == KHAOZ_OK)
                result.destroyed = khaoz_gpu_device_destroy(id, nullptr);
            result.created.set_value(status);
            for (uint32_t i = 0; i < count; ++i)
                if (adapters[i].rejection == nullptr)
                    return static_cast<int32_t>(i);
            return -1;
        };
        request.selection_context = &nested;

        headless device(request);
        ok(completed.get());
        ok(nested.destroyed);
        device.verify_and_close();
    }

    TEST_CASE("HeadlessDevice") {
        headless device;
        khaoz_gpu_device_info info{};
        ok(describe_device(device.id, &info, nullptr));
        CHECK(info.adapter_name[0] != '\0');
        struct legacy_output {
            khaoz_gpu_device_info info{};
            uint32_t canary{0xcafe1234u};
        } old;
        static_assert(sizeof(khaoz_gpu_device_info) == 308);
        ok(khaoz_gpu_device_describe(device.id, &old.info, nullptr));
        CHECK(std::memcmp(old.info.adapter_name, info.adapter_name, sizeof(info.adapter_name)) == 0);
        CHECK(old.canary == 0xcafe1234u);
        const auto* requested = requested_vulkan_device();
        if (requested != nullptr && std::string_view(requested) == "llvmpipe")
            CHECK(info.software_adapter == 1);
        device.verify_and_close();
    }

    TEST_CASE("BufferTransfer") {
        headless device;
        const auto source = device.buffer(KHAOZ_GPU_BUFFER_VERTEX);
        const auto target = device.buffer(KHAOZ_GPU_BUFFER_STAGING);
        const auto list = device.recording();
        khaoz_gpu_handle fence{};
        ok(khaoz_gpu_fence_create(device.id, &fence, nullptr));

        std::array<uint8_t, 7> expected{0x01, 0x23, 0x45, 0x67, 0x89, 0xab, 0xcd};
        ok(khaoz_gpu_buffer_update(device.id, source, 4, expected.data(), sizeof(expected), nullptr));
        ok(khaoz_gpu_commands_copy_buffer(device.id, list, source, 4, target, 8, sizeof(expected), nullptr));
        ok(khaoz_gpu_commands_end(device.id, list, nullptr));
        ok(khaoz_gpu_submit(device.id, list, &fence, 1, nullptr));

        uint32_t completed{};
        ok(khaoz_gpu_device_wait(device.id, forever, &completed, nullptr));
        REQUIRE(completed == 1);

        decltype(expected) actual{};
        ok(khaoz_gpu_buffer_try_read(device.id, target, fence, 8, actual.data(), sizeof(actual), &completed, nullptr));
        REQUIRE(completed == 1);
        CHECK(actual == expected);
        ok(khaoz_gpu_fence_reset(device.id, fence, nullptr));
        ok(khaoz_gpu_fence_signaled(device.id, fence, &completed, nullptr));
        CHECK(completed == 0);
        device.verify_and_close();
    }

    TEST_CASE("WrongOwner") {
        headless owner;
        headless other;
        const auto source = owner.buffer(KHAOZ_GPU_BUFFER_VERTEX);
        const auto target = owner.buffer(KHAOZ_GPU_BUFFER_STAGING);
        const auto foreign = other.buffer(KHAOZ_GPU_BUFFER_VERTEX);
        const auto list = owner.recording();

        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_commands_copy_buffer(owner.id, list, foreign, 0, target, 0, 4, &refusal) ==
              KHAOZ_ERROR_WRONG_OWNER);
        CHECK(refusal.reason == khaoz::gpu::abi_u32(KHAOZ_GPU_REASON_OWNER));
        CHECK(refusal.subject == foreign);
        CHECK(refusal.expected_owner == owner.id);
        CHECK(refusal.actual_owner == other.id);
        ok(khaoz_gpu_commands_copy_buffer(owner.id, list, source, 0, target, 0, 4, nullptr));
        owner.verify_and_close();
        other.verify_and_close();
    }

    TEST_CASE("StaleHandle") {
        headless device;
        const auto stale = device.buffer(KHAOZ_GPU_BUFFER_VERTEX);
        ok(khaoz_gpu_resource_destroy(device.id, stale, nullptr));
        const auto source = device.buffer(KHAOZ_GPU_BUFFER_VERTEX);
        const auto target = device.buffer(KHAOZ_GPU_BUFFER_STAGING);
        const auto list = device.recording();

        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_commands_copy_buffer(device.id, list, stale, 0, target, 0, 4, &refusal) ==
              KHAOZ_ERROR_STALE_HANDLE);
        CHECK(refusal.reason == khaoz::gpu::abi_u32(KHAOZ_GPU_REASON_STALE));
        CHECK(refusal.subject == stale);
        ok(khaoz_gpu_commands_copy_buffer(device.id, list, source, 0, target, 0, 4, nullptr));
        device.verify_and_close();
    }

    TEST_CASE("RecordedBufferSurvivesDisposal") {
        headless device;
        const auto source = device.buffer(KHAOZ_GPU_BUFFER_VERTEX);
        const auto target = device.buffer(KHAOZ_GPU_BUFFER_STAGING);
        const auto list = device.recording();
        uint32_t expected = 0x12345678;
        ok(khaoz_gpu_commands_update_buffer(device.id, list, source, 0, &expected, sizeof(expected), nullptr));
        ok(khaoz_gpu_commands_copy_buffer(device.id, list, source, 0, target, 0, sizeof(expected), nullptr));
        ok(khaoz_gpu_resource_destroy(device.id, source, nullptr));
        ok(khaoz_gpu_commands_end(device.id, list, nullptr));
        ok(khaoz_gpu_submit(device.id, list, nullptr, 0, nullptr));
        ok(khaoz_gpu_resource_destroy(device.id, list, nullptr));
        void* mapped{};
        ok(khaoz_gpu_buffer_map(device.id, target, KHAOZ_GPU_MAP_READ, &mapped, nullptr));
        REQUIRE(mapped != nullptr);
        CHECK(*static_cast<const uint32_t*>(mapped) == expected);
        ok(khaoz_gpu_buffer_unmap(device.id, target, nullptr));
        device.verify_and_close();
    }
}

namespace {

uint32_t combined_depth_stencil_format(const khaoz_gpu_device_info& info) {
    using khaoz::gpu::abi_u32;
    const auto d32 = abi_u32(KHAOZ_GPU_FORMAT_D32_FLOAT_S8_UINT);
    const auto d24 = abi_u32(KHAOZ_GPU_FORMAT_D24_UNORM_S8_UINT);
    REQUIRE((info.depth_attachment_formats & ((1u << d32) | (1u << d24))) != 0);
    return (info.depth_attachment_formats & (1u << d32)) != 0 ? d32 : d24;
}

} // namespace

#ifndef _WIN32
#include "gpu_wait_control.hpp"
#endif

TEST_SUITE("GpuWait") {
    TEST_CASE("FiniteDrainFlushesQueuedTextureSetup") {
        using khaoz::gpu::abi_u32;
        headless device;
        const khaoz_gpu_texture_desc image{sizeof(image),
                                           KHAOZ_GPU_DESCRIPTOR_VERSION,
                                           1,
                                           1,
                                           1,
                                           1,
                                           abi_u32(KHAOZ_GPU_FORMAT_R8_UNORM),
                                           abi_u32(KHAOZ_GPU_TEXTURE_SAMPLED),
                                           1,
                                           0};
        const auto texture = device.texture(image);
        const khaoz_gpu_texture_region region{sizeof(region), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0, 0, 0, 1, 1};
        const uint8_t texel = 47;
        ok(khaoz_gpu_texture_update(device.id, texture, &region, &texel, sizeof(texel), nullptr));

        uint32_t completed{};
        constexpr uint64_t wait_budget_ns = 10'000'000'000;
        ok(khaoz_gpu_device_wait(device.id, wait_budget_ns, &completed, nullptr));
        CHECK(completed == 1);
        ok(khaoz_gpu_device_wait(device.id, 0, &completed, nullptr));
        CHECK(completed == 1);
        device.verify_and_close();
    }

#ifndef _WIN32
    TEST_CASE("InconclusiveWait") {
        const wait_control control;
        headless device;
        const auto source = device.buffer(KHAOZ_GPU_BUFFER_VERTEX);
        const auto target = device.buffer(KHAOZ_GPU_BUFFER_STAGING);
        const auto list = device.recording();
        khaoz_gpu_handle fence{};
        ok(khaoz_gpu_fence_create(device.id, &fence, nullptr));

        const uint32_t expected = 0x12345678;
        ok(khaoz_gpu_commands_update_buffer(device.id, list, source, 0, &expected, sizeof(expected), nullptr));
        control.invoke(gpu_fixture_command::observe_transfer_source);
        ok(khaoz_gpu_commands_copy_buffer(device.id, list, source, 0, target, 0, sizeof(expected), nullptr));
        ok(khaoz_gpu_commands_end(device.id, list, nullptr));
        ok(khaoz_gpu_submit(device.id, list, &fence, 1, nullptr));
        ok(khaoz_gpu_resource_destroy(device.id, source, nullptr));
        ok(khaoz_gpu_resource_destroy(device.id, list, nullptr));

        uint32_t completed{};
        ok(khaoz_gpu_device_wait(device.id, 0, &completed, nullptr));
        REQUIRE(completed == 0);
        CHECK(control.transfer_source_state() == 1u);
        uint32_t actual = ~expected;
        ok(khaoz_gpu_buffer_try_read(device.id, target, fence, 0, &actual, sizeof(actual), &completed, nullptr));
        CHECK(completed == 0);
        CHECK(actual == ~expected);
        ok(khaoz_gpu_device_wait(device.id, forever, &completed, nullptr));
        REQUIRE(completed == 1);
        ok(khaoz_gpu_buffer_try_read(device.id, target, fence, 0, &actual, sizeof(actual), &completed, nullptr));
        REQUIRE(completed == 1);
        CHECK(actual == expected);
        CHECK(control.transfer_source_state() == 2u);
        device.verify_and_close();
    }
#endif
}

#ifndef _WIN32
#include <volk.h>

namespace {

khaoz_gpu_handle pipeline_fixture_program(const headless& device,
                                          std::span<const khaoz_gpu_shader_binding> bindings = {}) {
    const khaoz_gpu_shader_stage_desc vertex{
        sizeof(vertex), KHAOZ_GPU_DESCRIPTOR_VERSION, shader_fixture_words.data(), "vert", shader_fixture_bytes, 4, 0};
    auto fragment = vertex;
    fragment.entry_point = "frag";
    const khaoz_gpu_shader_program_desc desc{sizeof(desc),    KHAOZ_GPU_DESCRIPTOR_VERSION,          &vertex, &fragment,
                                             bindings.data(), static_cast<uint32_t>(bindings.size())};
    khaoz_gpu_handle program{};
    ok(khaoz_gpu_shader_program_create(device.id, &desc, &program, nullptr));
    return program;
}

khaoz_gpu_handle pipeline_fixture_layout(const headless& device, const khaoz_gpu_resource_layout_element& element) {
    const khaoz_gpu_resource_layout_desc desc{sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, &element, 1};
    khaoz_gpu_handle layout{};
    ok(khaoz_gpu_resource_layout_create(device.id, &desc, &layout, nullptr));
    return layout;
}

khaoz_gpu_graphics_pipeline_desc pipeline_fixture_desc(khaoz_gpu_handle program) {
    using khaoz::gpu::abi_u32;
    static constexpr khaoz_gpu_pipeline_attachment color{
        sizeof(color), KHAOZ_GPU_DESCRIPTOR_VERSION, abi_u32(KHAOZ_GPU_FORMAT_BGRA8_UNORM), 0, 0, 0, 0, 0, 0, 0};
    khaoz_gpu_graphics_pipeline_desc desc{};
    desc.size = sizeof(desc);
    desc.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    desc.program = program;
    desc.colors = &color;
    desc.color_count = 1;
    desc.sample_count = 1;
    desc.depth_clip = 1;
    return desc;
}

struct transfer_destination {
    khaoz_gpu_handle staging;
    khaoz_gpu_handle completion;
};

void submit_transfer(const headless& device, const transfer_destination& target) {
    const auto buffer = device.buffer(KHAOZ_GPU_BUFFER_VERTEX);
    const auto list = device.recording();
    const uint32_t contents = 0xfeed;
    ok(khaoz_gpu_commands_update_buffer(device.id, list, buffer, 0, &contents, sizeof(contents), nullptr));
    ok(khaoz_gpu_commands_copy_buffer(device.id, list, buffer, 0, target.staging, 0, sizeof(contents), nullptr));
    ok(khaoz_gpu_commands_end(device.id, list, nullptr));
    ok(khaoz_gpu_submit(device.id, list, &target.completion, 1, nullptr));
    ok(khaoz_gpu_resource_destroy(device.id, list, nullptr));
    ok(khaoz_gpu_resource_destroy(device.id, buffer, nullptr));
}

} // namespace

TEST_SUITE("GpuWait") {
    TEST_CASE("AttachmentInitializationClearsAllMipsAndLayers") {
        using khaoz::gpu::abi_u32;
        const wait_control control;
        auto request = headless_request();
        request.validation = abi_u32(KHAOZ_GPU_VALIDATION_SYNC);
        headless device(request);
        khaoz_gpu_device_info info{};
        ok(describe_device(device.id, &info, nullptr));
        khaoz_gpu_texture_desc image{sizeof(image),
                                     KHAOZ_GPU_DESCRIPTOR_VERSION,
                                     4,
                                     4,
                                     3,
                                     2,
                                     combined_depth_stencil_format(info),
                                     abi_u32(KHAOZ_GPU_TEXTURE_DEPTH_STENCIL),
                                     1,
                                     1};
        const auto verify_range = [&](const gpu_fixture_attachment_initialization& clear) {
            CHECK(clear.base_mip == 0);
            CHECK(clear.mip_count == image.mip_levels);
            CHECK(clear.base_layer == 0);
            CHECK(clear.layer_count == image.array_layers);
        };

        device.texture(image);
        const auto depth = control.attachment_initialization();
        CHECK(depth.depth == 0);
        CHECK(depth.stencil == 0);
        CHECK(depth.aspects == (abi_u32(VK_IMAGE_ASPECT_DEPTH_BIT) | abi_u32(VK_IMAGE_ASPECT_STENCIL_BIT)));
        verify_range(depth);

        image.format = abi_u32(KHAOZ_GPU_FORMAT_RGBA8_UNORM);
        image.usage = abi_u32(KHAOZ_GPU_TEXTURE_RENDER_TARGET);
        device.texture(image);
        const auto color = control.attachment_initialization();
        CHECK(color.color == std::array<float, 4>{});
        CHECK(color.aspects == abi_u32(VK_IMAGE_ASPECT_COLOR_BIT));
        verify_range(color);
        uint32_t completed{};
        ok(khaoz_gpu_device_wait(device.id, forever, &completed, nullptr));
        CHECK(completed == 1);
        device.verify_and_close();
    }

    TEST_CASE("DepthStencilClearKeepsSeparateStoreActions") {
        using khaoz::gpu::abi_u32;
        const wait_control control;
        auto request = headless_request();
        request.validation = abi_u32(KHAOZ_GPU_VALIDATION_SYNC);
        headless device(request);
        khaoz_gpu_device_info info{};
        ok(describe_device(device.id, &info, nullptr));
        const auto format = combined_depth_stencil_format(info);
        auto usage = abi_u32(KHAOZ_GPU_TEXTURE_DEPTH_STENCIL);
        if ((info.sampled_depth_attachment_formats & (1u << format)) != 0)
            usage |= abi_u32(KHAOZ_GPU_TEXTURE_SAMPLED);
        const khaoz_gpu_texture_desc image{
            sizeof(image), KHAOZ_GPU_DESCRIPTOR_VERSION, 2, 2, 1, 1, format, usage, 1, 0};
        const auto depth = device.texture(image);
        uint32_t completed{};
        ok(khaoz_gpu_device_wait(device.id, forever, &completed, nullptr));
        REQUIRE(completed == 1);
        const khaoz_gpu_framebuffer_desc target{sizeof(target), KHAOZ_GPU_DESCRIPTOR_VERSION, nullptr, 0, depth};
        khaoz_gpu_handle framebuffer{};
        ok(khaoz_gpu_framebuffer_create(device.id, &target, &framebuffer, nullptr));
        const khaoz_gpu_attachment_store_desc stores{sizeof(stores), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 1, 0};
        const auto commands = device.recording();
        ok(khaoz_gpu_commands_set_framebuffer(device.id, commands, framebuffer, &stores, nullptr));
        ok(khaoz_gpu_commands_clear_depth(device.id, commands, 0.25f, nullptr));
        ok(khaoz_gpu_commands_end(device.id, commands, nullptr));
        const auto observed = control.depth_rendering();
        CHECK(observed.clear_depth == 0.25f);
        CHECK(observed.clear_stencil == 0);
        CHECK(observed.depth_layout == abi_u32(VK_IMAGE_LAYOUT_DEPTH_STENCIL_ATTACHMENT_OPTIMAL));
        CHECK(observed.stencil_layout == observed.depth_layout);
        CHECK(observed.depth_load == abi_u32(VK_ATTACHMENT_LOAD_OP_CLEAR));
        CHECK(observed.stencil_load == abi_u32(VK_ATTACHMENT_LOAD_OP_CLEAR));
        CHECK(observed.depth_store == abi_u32(VK_ATTACHMENT_STORE_OP_DONT_CARE));
        CHECK(observed.stencil_store == abi_u32(VK_ATTACHMENT_STORE_OP_STORE));
        ok(khaoz_gpu_resource_destroy(device.id, framebuffer, nullptr));
        ok(khaoz_gpu_resource_destroy(device.id, depth, nullptr));
        ok(khaoz_gpu_submit(device.id, commands, nullptr, 0, nullptr));
        ok(khaoz_gpu_device_wait(device.id, 0, &completed, nullptr));
        CHECK(completed == 0);
        CHECK(control.depth_rendering().attachment_live);
        ok(khaoz_gpu_device_wait(device.id, forever, &completed, nullptr));
        CHECK(completed == 1);
        CHECK_FALSE(control.depth_rendering().attachment_live);
        device.verify_and_close();
    }

    TEST_CASE("GraphicsPipelineRefusesMultisamplingOnCapableAdapter") {
        using khaoz::gpu::abi_u32;
        const wait_control control;
        control.invoke(gpu_fixture_command::attachment_profile);
        headless device;
        auto desc = pipeline_fixture_desc(pipeline_fixture_program(device));
        khaoz_gpu_handle pipeline{};
        khaoz_gpu_refusal refusal{};
        desc.sample_count = 4;
        CHECK(khaoz_gpu_graphics_pipeline_create(device.id, &desc, &pipeline, &refusal) == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(pipeline == 0);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_PIPELINE_FEATURE));
        CHECK(refusal.binding == abi_u32(KHAOZ_GPU_PIPELINE_FIELD_SAMPLE_COUNT));
        CHECK(refusal.invalid_value == 4);

        desc.sample_count = 3;
        CHECK(khaoz_gpu_graphics_pipeline_create(device.id, &desc, &pipeline, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(pipeline == 0);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_PIPELINE_ENUM));
        CHECK(refusal.binding == abi_u32(KHAOZ_GPU_PIPELINE_FIELD_SAMPLE_COUNT));
        CHECK(refusal.invalid_value == 3);

        desc.sample_count = 1;
        ok(khaoz_gpu_graphics_pipeline_create(device.id, &desc, &pipeline, nullptr));
        CHECK(pipeline != 0);
        device.verify_and_close();
    }

    TEST_CASE("GraphicsPipelinesSharePipelineLayoutBySetList") {
        using khaoz::gpu::abi_u32;
        headless device;
        const wait_control control;
        const auto sampler = abi_u32(KHAOZ_GPU_RESOURCE_SAMPLER);
        const std::array bindings{
            khaoz_gpu_shader_binding{sizeof(khaoz_gpu_shader_binding), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0, sampler}};
        auto desc = pipeline_fixture_desc(pipeline_fixture_program(device, bindings));
        auto element =
            khaoz_gpu_resource_layout_element{sizeof(khaoz_gpu_resource_layout_element), KHAOZ_GPU_DESCRIPTOR_VERSION,
                                              sampler, abi_u32(KHAOZ_GPU_SHADER_FRAGMENT), 0};
        const auto first = pipeline_fixture_layout(device, element);
        const auto compatible = pipeline_fixture_layout(device, element);
        REQUIRE(first != compatible);
        element.stages |= abi_u32(KHAOZ_GPU_SHADER_VERTEX);
        const auto different = pipeline_fixture_layout(device, element);
        desc.layout_count = 1;
        desc.layouts = &first;
        khaoz_gpu_handle pipeline{};
        ok(khaoz_gpu_graphics_pipeline_create(device.id, &desc, &pipeline, nullptr));
        const auto canonical = control.pipeline_info().layout;
        REQUIRE(canonical != 0);
        desc.layouts = &different;
        ok(khaoz_gpu_graphics_pipeline_create(device.id, &desc, &pipeline, nullptr));
        const auto incompatible = control.pipeline_info().layout;
        REQUIRE(incompatible != 0);
        CHECK(incompatible != canonical);
        desc.layouts = &compatible;
        ok(khaoz_gpu_graphics_pipeline_create(device.id, &desc, &pipeline, nullptr));
        CHECK(control.pipeline_info().layout == canonical);
        device.verify_and_close();
    }

    TEST_CASE("GraphicsPipelineRefusesAggregateDescriptorLimit") {
        using khaoz::gpu::abi_u32;
        auto kind = KHAOZ_GPU_RESOURCE_SAMPLER;
        auto rule = KHAOZ_GPU_PIPELINE_LIMIT_STAGE_SAMPLERS;
        auto stage = abi_u32(KHAOZ_GPU_SHADER_FRAGMENT);
        uint32_t limit = 1;
        uint32_t second_dynamic = 0;
        SUBCASE("samplers count against each visible stage") {}
        SUBCASE("fragment resources include color outputs") {
            kind = KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY;
            rule = KHAOZ_GPU_PIPELINE_LIMIT_STAGE_RESOURCES;
            limit = 2;
        }
        SUBCASE("storage buffers count across disjoint stages") {
            kind = KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_ONLY;
            rule = KHAOZ_GPU_PIPELINE_LIMIT_LAYOUT_STORAGE_BUFFERS;
            stage = 0;
        }
        SUBCASE("plain and dynamic uniforms count together across the layout") {
            kind = KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER;
            rule = KHAOZ_GPU_PIPELINE_LIMIT_LAYOUT_UNIFORM_BUFFERS;
            stage = 0;
            second_dynamic = 1;
        }

        const wait_control control;
        control.invoke(gpu_fixture_command::limit_pipeline_descriptors);
        headless device;
        auto element =
            khaoz_gpu_resource_layout_element{sizeof(khaoz_gpu_resource_layout_element), KHAOZ_GPU_DESCRIPTOR_VERSION,
                                              abi_u32(kind), abi_u32(KHAOZ_GPU_SHADER_FRAGMENT), 0};
        std::array layouts{pipeline_fixture_layout(device, element), khaoz_gpu_handle{}};
        if (stage == 0)
            element.stages = abi_u32(KHAOZ_GPU_SHADER_VERTEX);
        element.dynamic_offset = second_dynamic;
        layouts[1] = pipeline_fixture_layout(device, element);
        std::array bindings{khaoz_gpu_shader_binding{sizeof(khaoz_gpu_shader_binding), KHAOZ_GPU_DESCRIPTOR_VERSION, 0,
                                                     0, abi_u32(kind)},
                            khaoz_gpu_shader_binding{sizeof(khaoz_gpu_shader_binding), KHAOZ_GPU_DESCRIPTOR_VERSION, 1,
                                                     0, abi_u32(kind)}};
        auto desc = pipeline_fixture_desc(pipeline_fixture_program(device, bindings));
        desc.layouts = layouts.data();
        desc.layout_count = static_cast<uint32_t>(layouts.size());
        khaoz_gpu_handle pipeline{};
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_graphics_pipeline_create(device.id, &desc, &pipeline, &refusal) == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(pipeline == 0);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_PIPELINE_DESCRIPTOR_LIMIT));
        CHECK(refusal.binding == abi_u32(rule));
        CHECK(refusal.shader_stage == stage);
        CHECK(refusal.invalid_value == limit + 1);
        CHECK(refusal.limit == limit);

        element.stages = abi_u32(KHAOZ_GPU_SHADER_VERTEX);
        element.dynamic_offset = 0;
        if (stage == 0) {
            element.kind = bindings[1].kind = abi_u32(KHAOZ_GPU_RESOURCE_SAMPLER);
            desc.program = pipeline_fixture_program(device, bindings);
        }
        layouts[1] = pipeline_fixture_layout(device, element);
        ok(khaoz_gpu_graphics_pipeline_create(device.id, &desc, &pipeline, nullptr));
        REQUIRE(pipeline != 0);
        device.verify_and_close();
    }

    TEST_CASE("GraphicsPipelineRequiresBlendSupportForEnabledColorAttachment") {
        using khaoz::gpu::abi_u32;
        const wait_control control;
        control.invoke(gpu_fixture_command::disable_bgra8_blending);
        headless device;
        auto desc = pipeline_fixture_desc(pipeline_fixture_program(device));
        auto color = *desc.colors;
        color.blend_enabled = 1;
        desc.colors = &color;
        khaoz_gpu_handle pipeline{};
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_graphics_pipeline_create(device.id, &desc, &pipeline, &refusal) == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(pipeline == 0);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_PIPELINE_COLOR_BLEND));
        CHECK(refusal.invalid_value == color.format);
        CHECK(refusal.binding == 0);

        color.blend_enabled = 0;
        ok(khaoz_gpu_graphics_pipeline_create(device.id, &desc, &pipeline, nullptr));
        REQUIRE(pipeline != 0);
        device.verify_and_close();
    }

    TEST_CASE("GraphicsPipelineUsesCompiledStagesAndRenderingFormats") {
        using khaoz::gpu::abi_u32;
        headless device;
        const wait_control control;
        auto desc = pipeline_fixture_desc(pipeline_fixture_program(device));
        desc.has_depth = 1;
        desc.depth_format = abi_u32(KHAOZ_GPU_FORMAT_R32_FLOAT);
        desc.depth_test = 1;
        desc.depth_write = 1;
        desc.depth_compare = abi_u32(KHAOZ_GPU_COMPARE_LESS_EQUAL);
        khaoz_gpu_handle pipeline{};
        ok(khaoz_gpu_graphics_pipeline_create(device.id, &desc, &pipeline, nullptr));
        REQUIRE(pipeline != 0);
        const auto observed = control.pipeline_info();
        CHECK(observed.dynamic_rendering == 1);
        CHECK(observed.color_format == abi_u32(VK_FORMAT_B8G8R8A8_UNORM));
        CHECK(observed.depth_format == abi_u32(VK_FORMAT_D32_SFLOAT));
        CHECK(observed.stencil_format == abi_u32(VK_FORMAT_UNDEFINED));
        ok(khaoz_gpu_resource_destroy(device.id, pipeline, nullptr));
        device.verify_and_close();
    }

    TEST_CASE("LossRetainsAcceptedUploadUntilIdleIsEstablished") {
        const wait_control control;
        headless device;
        const auto buffer = device.buffer(KHAOZ_GPU_BUFFER_VERTEX);
        const uint32_t contents = 0xfeed;
        khaoz_gpu_refusal refusal{};
        control.invoke(gpu_fixture_command::lose_next_submit);
        REQUIRE(khaoz_gpu_buffer_update(device.id, buffer, 0, &contents, sizeof(contents), &refusal) ==
                KHAOZ_ERROR_FAULTED);
        REQUIRE(refusal.reason == khaoz::gpu::abi_u32(KHAOZ_GPU_REASON_DEVICE_LOST));
        khaoz_gpu_device_info info{};
        ok(describe_device(device.id, &info, nullptr));
        CHECK(info.device_lost == 1);
        CHECK(info.validation_errors == 0);

        control.invoke(gpu_fixture_command::fail_next_idle);
        REQUIRE(khaoz_gpu_device_destroy(device.id, &refusal) == KHAOZ_ERROR_OUT_OF_MEMORY);
        ok(describe_device(device.id, &info, nullptr));
        CHECK(info.validation_errors == 0);
        device.verify_and_close();
    }

    TEST_CASE("DestroyDrainsWorkHeldInFlight") {
        const wait_control control;
        headless device;
        const auto target = device.buffer(KHAOZ_GPU_BUFFER_STAGING);
        khaoz_gpu_handle completion{};
        ok(khaoz_gpu_fence_create(device.id, &completion, nullptr));
        submit_transfer(device, {target, completion});
        control.invoke(gpu_fixture_command::hold_blocking_wait);
        auto destruction =
            std::async(std::launch::async, [id = device.id] { return khaoz_gpu_device_destroy(id, nullptr); });
        control.invoke(gpu_fixture_command::await_blocking_wait);
        uint32_t signaled{};
        const auto poll = khaoz_gpu_fence_signaled(device.id, completion, &signaled, nullptr);
        control.invoke(gpu_fixture_command::release_blocking_wait);
        ok(destruction.get());
        const auto retired_device = std::exchange(device.id, 0);
        ok(poll);
        CHECK(signaled == 0);
        CHECK(device.validation_errors.load() == 0);
        khaoz_gpu_device_info info{};
        CHECK(describe_device(retired_device, &info, nullptr) == KHAOZ_ERROR_STALE_HANDLE);
    }

    TEST_CASE("PollAndReadDoNotWaitBehindAnActiveDrain") {
        const wait_control control;
        headless device;
        const auto target = device.buffer(KHAOZ_GPU_BUFFER_STAGING);
        khaoz_gpu_handle completion{};
        ok(khaoz_gpu_fence_create(device.id, &completion, nullptr));
        submit_transfer(device, {target, completion});
        control.invoke(gpu_fixture_command::hold_blocking_wait);
        uint32_t drained{};
        auto drain = std::async(std::launch::async,
                                [&] { return khaoz_gpu_device_wait(device.id, forever, &drained, nullptr); });
        control.invoke(gpu_fixture_command::await_blocking_wait);
        uint32_t signaled{};
        uint32_t completed{};
        uint32_t destination = 0x68;
        const auto poll = khaoz_gpu_fence_signaled(device.id, completion, &signaled, nullptr);
        const auto read = khaoz_gpu_buffer_try_read(device.id, target, completion, 0, &destination, sizeof(destination),
                                                    &completed, nullptr);
        control.invoke(gpu_fixture_command::release_blocking_wait);
        ok(drain.get());
        ok(poll);
        ok(read);
        CHECK(signaled == 0);
        CHECK(completed == 0);
        CHECK(destination == 0x68);
        REQUIRE(drained == 1);
        ok(khaoz_gpu_buffer_try_read(device.id, target, completion, 0, &destination, sizeof(destination), &completed,
                                     nullptr));
        REQUIRE(completed == 1);
        CHECK(destination == 0xfeed);
        device.verify_and_close();
    }

    TEST_CASE("PollAndReadDoNotWaitBehindSubmission") {
        const wait_control control;
        headless device;
        const auto staging = device.buffer(KHAOZ_GPU_BUFFER_STAGING);
        const auto list = device.recording();
        khaoz_gpu_handle fence{};
        ok(khaoz_gpu_fence_create(device.id, &fence, nullptr));
        const uint32_t contents = 0xfeed;
        ok(khaoz_gpu_commands_update_buffer(device.id, list, staging, 0, &contents, sizeof(contents), nullptr));
        ok(khaoz_gpu_commands_end(device.id, list, nullptr));

        control.invoke(gpu_fixture_command::hold_submit);
        auto submission =
            std::async(std::launch::async, [&] { return khaoz_gpu_submit(device.id, list, &fence, 1, nullptr); });
        control.invoke(gpu_fixture_command::await_submit);
        uint32_t signaled = 1;
        uint32_t completed = 1;
        uint32_t destination = 0x68;
        const auto poll = khaoz_gpu_fence_signaled(device.id, fence, &signaled, nullptr);
        const auto read = khaoz_gpu_buffer_try_read(device.id, staging, fence, 0, &destination, sizeof(destination),
                                                    &completed, nullptr);
        control.invoke(gpu_fixture_command::release_submit);
        ok(submission.get());

        ok(poll);
        ok(read);
        CHECK(signaled == 0);
        CHECK(completed == 0);
        CHECK(destination == 0x68);
        ok(khaoz_gpu_device_wait(device.id, forever, &completed, nullptr));
        ok(khaoz_gpu_buffer_try_read(device.id, staging, fence, 0, &destination, sizeof(destination), &completed,
                                     nullptr));
        REQUIRE(completed == 1);
        CHECK(destination == contents);
        device.verify_and_close();
    }

    TEST_CASE("ReadbackRefusesInvalidInputsWhileSubmissionHoldsDevice") {
        const wait_control control;
        headless foreign;
        const auto foreign_fence = foreign.fence();
        headless device;
        const auto target = device.buffer(KHAOZ_GPU_BUFFER_STAGING);
        const auto completion = device.fence();
        const auto stale = device.fence();
        ok(khaoz_gpu_resource_destroy(device.id, stale, nullptr));
        const auto replacement = device.fence();
        CHECK(replacement != stale);

        const auto list = device.recording();
        const uint32_t contents = 0xfeed;
        ok(khaoz_gpu_commands_update_buffer(device.id, list, target, 0, &contents, sizeof(contents), nullptr));
        ok(khaoz_gpu_commands_end(device.id, list, nullptr));

        control.invoke(gpu_fixture_command::hold_submit);
        auto submission =
            std::async(std::launch::async, [&] { return khaoz_gpu_submit(device.id, list, &completion, 1, nullptr); });
        control.invoke(gpu_fixture_command::await_submit);

        struct probe_result {
            khaoz_status status{};
            uint32_t completed{1};
            uint32_t destination{0x68};
            khaoz_gpu_refusal refusal{};
        };
        const auto read = [&](khaoz_gpu_handle fence, uint32_t offset) {
            probe_result result;
            result.status = khaoz_gpu_buffer_try_read(device.id, target, fence, offset, &result.destination,
                                                      sizeof(result.destination), &result.completed, &result.refusal);
            return result;
        };
        struct poll_result {
            khaoz_status status{};
            uint32_t signaled{1};
            khaoz_gpu_refusal refusal{};
        };
        const auto poll = [&](khaoz_gpu_handle fence) {
            poll_result result;
            result.status = khaoz_gpu_fence_signaled(device.id, fence, &result.signaled, &result.refusal);
            return result;
        };
        const auto foreign_poll = poll(foreign_fence);
        const auto stale_poll = poll(stale);
        const auto wrong_kind_poll = poll(target);
        const auto valid_poll = poll(completion);
        const auto other = read(foreign_fence, 0);
        const auto revoked = read(stale, 0);
        const auto unaligned = read(completion, 1);
        const auto valid = read(completion, 0);
        control.invoke(gpu_fixture_command::release_submit);
        ok(submission.get());

        CHECK(foreign_poll.status == KHAOZ_ERROR_WRONG_OWNER);
        CHECK(foreign_poll.refusal.reason == khaoz::gpu::abi_u32(KHAOZ_GPU_REASON_OWNER));
        CHECK(foreign_poll.refusal.subject == foreign_fence);
        CHECK(foreign_poll.refusal.expected_owner == device.id);
        CHECK(foreign_poll.refusal.actual_owner == foreign.id);
        CHECK(stale_poll.status == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(stale_poll.refusal.reason == khaoz::gpu::abi_u32(KHAOZ_GPU_REASON_STALE));
        CHECK(stale_poll.refusal.subject == stale);
        CHECK(wrong_kind_poll.status == KHAOZ_ERROR_WRONG_KIND);
        CHECK(wrong_kind_poll.refusal.reason == khaoz::gpu::abi_u32(KHAOZ_GPU_REASON_KIND));
        CHECK(wrong_kind_poll.refusal.subject == target);
        CHECK(wrong_kind_poll.refusal.expected_kind == khaoz::gpu::abi_u32(KHAOZ_GPU_KIND_FENCE));
        CHECK(wrong_kind_poll.refusal.actual_kind == khaoz::gpu::abi_u32(KHAOZ_GPU_KIND_BUFFER));
        ok(valid_poll.status);
        CHECK(valid_poll.signaled == 0);

        CHECK(other.status == KHAOZ_ERROR_WRONG_OWNER);
        CHECK(other.refusal.reason == khaoz::gpu::abi_u32(KHAOZ_GPU_REASON_OWNER));
        CHECK(other.refusal.subject == foreign_fence);
        CHECK(other.refusal.expected_owner == device.id);
        CHECK(other.refusal.actual_owner == foreign.id);
        CHECK(revoked.status == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(revoked.refusal.reason == khaoz::gpu::abi_u32(KHAOZ_GPU_REASON_STALE));
        CHECK(revoked.refusal.subject == stale);
        CHECK(unaligned.status == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(unaligned.refusal.reason == khaoz::gpu::abi_u32(KHAOZ_GPU_REASON_ALIGNMENT));
        CHECK(unaligned.refusal.subject == target);
        for (const auto& result : {other, revoked, unaligned, valid}) {
            CHECK(result.completed == 0);
            CHECK(result.destination == 0x68);
        }
        ok(valid.status);
        uint32_t completed{};
        uint32_t destination{};
        ok(khaoz_gpu_device_wait(device.id, forever, &completed, nullptr));
        ok(khaoz_gpu_buffer_try_read(device.id, target, completion, 0, &destination, sizeof(destination), &completed,
                                     nullptr));
        REQUIRE(completed == 1);
        CHECK(destination == contents);
        device.verify_and_close();
        foreign.verify_and_close();
    }

    TEST_CASE("PreciseShaderProgramRequiresFloatControls") {
        using khaoz::gpu::abi_u32;
        const wait_control control;
        control.invoke(gpu_fixture_command::disable_float_controls);
        headless device;
        khaoz_gpu_device_info info{};
        ok(describe_device(device.id, &info, nullptr));
        CHECK(info.shader_float_controls == 0);
        khaoz_gpu_shader_stage_desc vertex{sizeof(vertex),
                                           KHAOZ_GPU_DESCRIPTOR_VERSION,
                                           shader_fixture_words.data(),
                                           "vert",
                                           shader_fixture_bytes,
                                           4,
                                           1};
        const khaoz_gpu_shader_stage_desc fragment{sizeof(fragment),
                                                   KHAOZ_GPU_DESCRIPTOR_VERSION,
                                                   shader_fixture_words.data(),
                                                   "frag",
                                                   shader_fixture_bytes,
                                                   4,
                                                   0};
        const khaoz_gpu_shader_program_desc desc{
            sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, &vertex, &fragment, nullptr, 0};
        khaoz_gpu_handle program{};
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_shader_program_create(device.id, &desc, &program, &refusal) == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_FLOAT_CONTROLS));
        CHECK(refusal.shader_stage == abi_u32(KHAOZ_GPU_SHADER_VERTEX));
        CHECK(program == 0);

        vertex.precise = 0;
        ok(khaoz_gpu_shader_program_create(device.id, &desc, &program, nullptr));
        device.verify_and_close();
    }

    TEST_CASE("DescriptorFreeFailureReachesDeviceDiagnostics") {
        using khaoz::gpu::abi_u32;
        struct report {
            bool received{};
            int32_t result{};
            uint32_t unrelated_errors{};
        };
        const wait_control control;
        report seen;
        auto request = headless_request();
        request.validation_context = &seen;
        // The validation ABI fixes the flag and result field widths.
        // NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
        request.validation_sink = [](void* context, uint32_t is_error, int32_t id, const char* name, const char*) {
            auto& observed = *static_cast<report*>(context);
            if (is_error == 0)
                return;
            if (name != nullptr && std::string_view{name} == "vkFreeDescriptorSets") {
                observed.received = true;
                observed.result = id;
            } else {
                ++observed.unrelated_errors;
            }
        };
        headless device(request);
        khaoz_gpu_device_info info{};
        ok(describe_device(device.id, &info, nullptr));
        REQUIRE(info.validation_armed == 1);
        const auto buffer = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_UNIFORM));
        const khaoz_gpu_resource_layout_element element{sizeof(element), KHAOZ_GPU_DESCRIPTOR_VERSION,
                                                        abi_u32(KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER),
                                                        abi_u32(KHAOZ_GPU_SHADER_VERTEX), 0};
        const khaoz_gpu_resource_layout_desc layout_desc{sizeof(layout_desc), KHAOZ_GPU_DESCRIPTOR_VERSION, &element,
                                                         1};
        khaoz_gpu_handle layout{};
        ok(khaoz_gpu_resource_layout_create(device.id, &layout_desc, &layout, nullptr));
        const khaoz_gpu_resource_binding binding{sizeof(binding), KHAOZ_GPU_DESCRIPTOR_VERSION, buffer, 0, 16};
        const khaoz_gpu_resource_set_desc desc{sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, layout, &binding, 1};
        khaoz_gpu_handle set{};
        ok(khaoz_gpu_resource_set_create(device.id, &desc, &set, nullptr));

        control.invoke(gpu_fixture_command::fail_next_descriptor_free);
        ok(khaoz_gpu_resource_destroy(device.id, set, nullptr));
        uint32_t completed{};
        ok(khaoz_gpu_device_wait(device.id, forever, &completed, nullptr));
        CHECK(seen.received);
        CHECK(seen.result == -1);
        ok(khaoz_gpu_device_destroy(device.id, nullptr));
        device.id = 0;
        CHECK(seen.unrelated_errors == 0);
    }

    TEST_CASE("OrdinaryTextureMapDeliversValidation") {
        using khaoz::gpu::abi_u32;
        const wait_control control;
        headless device;
        const khaoz_gpu_texture_desc desc{sizeof(desc),
                                          KHAOZ_GPU_DESCRIPTOR_VERSION,
                                          1,
                                          1,
                                          1,
                                          1,
                                          abi_u32(KHAOZ_GPU_FORMAT_R8_UNORM),
                                          abi_u32(KHAOZ_GPU_TEXTURE_STAGING),
                                          1,
                                          0};
        const auto texture = device.texture(desc);
        control.invoke(gpu_fixture_command::report_validation_error);
        CHECK(device.validation_errors.load() == 0);

        khaoz_gpu_texture_mapping mapped{};
        ok(khaoz_gpu_texture_try_map(device.id, texture, 0, abi_u32(KHAOZ_GPU_MAP_WRITE), &mapped, nullptr));
        REQUIRE(mapped.data != nullptr);
        CHECK(device.validation_errors.load() == 1);
        ok(khaoz_gpu_texture_unmap(device.id, texture, nullptr));
    }

    TEST_CASE("TimestampLossPublishesWhileAnotherFaultSourceIsParked") {
        using khaoz::gpu::abi_u32;
        const wait_control control;
        headless device;
        const khaoz_gpu_timestamp_pool_desc pool_desc{sizeof(pool_desc), KHAOZ_GPU_DESCRIPTOR_VERSION, 1};
        khaoz_gpu_handle pool{};
        ok(khaoz_gpu_timestamp_pool_create(device.id, &pool_desc, &pool, nullptr));
        const auto commands = device.recording();
        khaoz_gpu_timestamp_command_desc marker{sizeof(marker), KHAOZ_GPU_DESCRIPTOR_VERSION, pool,
                                                abi_u32(KHAOZ_GPU_TIMESTAMP_BEGIN), 1};
        ok(khaoz_gpu_commands_timestamps(device.id, commands, &marker, nullptr));
        marker.operation = abi_u32(KHAOZ_GPU_TIMESTAMP_ARM_FINAL);
        marker.value = 0;
        ok(khaoz_gpu_commands_timestamps(device.id, commands, &marker, nullptr));
        ok(khaoz_gpu_commands_end(device.id, commands, nullptr));
        const auto fence = device.fence();
        ok(khaoz_gpu_submit(device.id, commands, &fence, 1, nullptr));
        uint32_t drained{};
        ok(khaoz_gpu_device_wait(device.id, forever, &drained, nullptr));

        control.invoke(gpu_fixture_command::hold_fault_counter);
        auto boundary =
            std::async(std::launch::async, [&] { return khaoz_gpu_device_frame_boundary(device.id, nullptr); });
        control.invoke(gpu_fixture_command::await_fault_counter);
        control.invoke(gpu_fixture_command::lose_next_timestamp_read);
        uint64_t tick = 47;
        const khaoz_gpu_timestamp_resolve_desc read{sizeof(read), KHAOZ_GPU_DESCRIPTOR_VERSION, fence, &tick, 1};
        khaoz_gpu_timestamp_resolve_result result{sizeof(result), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0, 0};
        khaoz_gpu_refusal refusal{};
        const auto status = khaoz_gpu_timestamp_try_resolve(device.id, pool, &read, &result, &refusal);
        control.invoke(gpu_fixture_command::release_fault_counter);
        ok(boundary.get());
        CHECK(status == KHAOZ_ERROR_FAULTED);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_DEVICE_LOST));
        CHECK(tick == 47);
        CHECK(khaoz_gpu_timestamp_try_resolve(device.id, pool, &read, &result, &refusal) == KHAOZ_ERROR_FAULTED);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_DEVICE_LOST));
        device.verify_and_close();
    }

    TEST_CASE("TimestampTailFollowsFinalizationAndHostAvailabilityFollowsDeviceIdle") {
        using khaoz::gpu::abi_u32;
        const wait_control control;
        control.invoke(gpu_fixture_command::require_idle_for_timestamp_queries);
        auto request = headless_request();
        request.validation = abi_u32(KHAOZ_GPU_VALIDATION_SYNC);
        headless device(request);
        const khaoz_gpu_texture_desc color{sizeof(color),
                                           KHAOZ_GPU_DESCRIPTOR_VERSION,
                                           4,
                                           4,
                                           1,
                                           1,
                                           abi_u32(KHAOZ_GPU_FORMAT_RGBA8_UNORM),
                                           abi_u32(KHAOZ_GPU_TEXTURE_RENDER_TARGET) |
                                               abi_u32(KHAOZ_GPU_TEXTURE_SAMPLED),
                                           1,
                                           0};
        const auto texture = device.texture(color);
        const khaoz_gpu_framebuffer_desc target{sizeof(target), KHAOZ_GPU_DESCRIPTOR_VERSION, &texture, 1, 0};
        khaoz_gpu_handle framebuffer{};
        ok(khaoz_gpu_framebuffer_create(device.id, &target, &framebuffer, nullptr));
        const khaoz_gpu_timestamp_pool_desc pool_desc{sizeof(pool_desc), KHAOZ_GPU_DESCRIPTOR_VERSION, 2};
        khaoz_gpu_handle pool{};
        ok(khaoz_gpu_timestamp_pool_create(device.id, &pool_desc, &pool, nullptr));
        const auto commands = device.recording();
        const auto record = [&](khaoz_gpu_timestamp_operation operation, uint32_t value) {
            const khaoz_gpu_timestamp_command_desc marker{sizeof(marker), KHAOZ_GPU_DESCRIPTOR_VERSION, pool,
                                                          abi_u32(operation), value};
            ok(khaoz_gpu_commands_timestamps(device.id, commands, &marker, nullptr));
        };
        record(KHAOZ_GPU_TIMESTAMP_BEGIN, 2);
        record(KHAOZ_GPU_TIMESTAMP_WRITE, 0);
        ok(khaoz_gpu_commands_set_framebuffer(device.id, commands, framebuffer, nullptr, nullptr));
        const khaoz_gpu_color_clear_desc clear{sizeof(clear), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 1, 0, 0, 1};
        ok(khaoz_gpu_commands_clear_color(device.id, commands, &clear, nullptr));
        record(KHAOZ_GPU_TIMESTAMP_ARM_FINAL, 1);
        control.invoke(gpu_fixture_command::observe_timestamp_tail);
        ok(khaoz_gpu_commands_end(device.id, commands, nullptr));
        CHECK(control.timestamp_tail_ordered());
        const auto fence = device.fence();
        std::array<uint64_t, 2> ticks{7, 9};
        const khaoz_gpu_timestamp_resolve_desc read{sizeof(read), KHAOZ_GPU_DESCRIPTOR_VERSION, fence, ticks.data(), 2};
        khaoz_gpu_timestamp_resolve_result result{sizeof(result), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0, 0};

        ok(khaoz_gpu_submit(device.id, commands, &fence, 1, nullptr));
        uint32_t drained{};
        ok(khaoz_gpu_device_wait(device.id, 0, &drained, nullptr));
        ok(khaoz_gpu_timestamp_try_resolve(device.id, pool, &read, &result, nullptr));
        CHECK(result.status == abi_u32(KHAOZ_GPU_TIMESTAMP_PENDING));
        CHECK(ticks == std::array<uint64_t, 2>{7, 9});
        ok(khaoz_gpu_device_wait(device.id, forever, &drained, nullptr));
        ok(khaoz_gpu_timestamp_try_resolve(device.id, pool, &read, &result, nullptr));
        CHECK(result.status == abi_u32(KHAOZ_GPU_TIMESTAMP_READY));
        CHECK(ticks[0] == 0);
        device.verify_and_close();
    }

    TEST_CASE("TimestampPollDefersPendingValidationDelivery") {
        using khaoz::gpu::abi_u32;
        enum class outcome : uint8_t { pending, sink_entered, poll_returned };
        struct observation {
            std::atomic<outcome> first{outcome::pending};
            std::atomic_bool release{};
            std::atomic_bool delivered{};
            void publish(outcome value) {
                auto expected = outcome::pending;
                if (first.compare_exchange_strong(expected, value))
                    first.notify_all();
            }
        } observed;
        const wait_control control;
        auto request = headless_request();
        request.validation = abi_u32(KHAOZ_GPU_VALIDATION_SYNC);
        request.validation_context = &observed;
        request.validation_sink = [](void* context, uint32_t, int32_t, const char* name, const char*) {
            if (name == nullptr || std::string_view{name} != "KE-fixture-message")
                return;
            auto& state = *static_cast<observation*>(context);
            state.publish(outcome::sink_entered);
            state.release.wait(false);
            state.delivered = true;
        };
        headless device(request);
        const khaoz_gpu_timestamp_pool_desc pool_desc{sizeof(pool_desc), KHAOZ_GPU_DESCRIPTOR_VERSION, 1};
        khaoz_gpu_handle pool{};
        ok(khaoz_gpu_timestamp_pool_create(device.id, &pool_desc, &pool, nullptr));
        const auto commands = device.recording();
        khaoz_gpu_timestamp_command_desc marker{sizeof(marker), KHAOZ_GPU_DESCRIPTOR_VERSION, pool,
                                                abi_u32(KHAOZ_GPU_TIMESTAMP_BEGIN), 1};
        ok(khaoz_gpu_commands_timestamps(device.id, commands, &marker, nullptr));
        marker.operation = abi_u32(KHAOZ_GPU_TIMESTAMP_ARM_FINAL);
        marker.value = 0;
        ok(khaoz_gpu_commands_timestamps(device.id, commands, &marker, nullptr));
        ok(khaoz_gpu_commands_end(device.id, commands, nullptr));
        uint64_t tick = 17;
        const khaoz_gpu_timestamp_resolve_desc read{sizeof(read), KHAOZ_GPU_DESCRIPTOR_VERSION, device.fence(), &tick,
                                                    1};
        khaoz_gpu_timestamp_resolve_result result{sizeof(result), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0, 0};

        control.invoke(gpu_fixture_command::report_validation_error);
        auto poll = std::async(std::launch::async, [&] {
            const auto status = khaoz_gpu_timestamp_try_resolve(device.id, pool, &read, &result, nullptr);
            observed.publish(outcome::poll_returned);
            return status;
        });
        observed.first.wait(outcome::pending);
        const auto first = observed.first.load();
        const bool delivered_while_polling = observed.delivered.load();
        observed.release = true;
        observed.release.notify_all();
        ok(poll.get());
        CHECK(first == outcome::poll_returned);
        CHECK_FALSE(delivered_while_polling);
        CHECK(result.status == abi_u32(KHAOZ_GPU_TIMESTAMP_PENDING));
        CHECK(tick == 17);
        if (first != outcome::poll_returned)
            return;
        observed.first.store(outcome::pending);
        observed.release = false;
        uint32_t drained{};
        auto delivery = std::async(std::launch::async, [&] {
            const auto status = khaoz_gpu_device_wait(device.id, forever, &drained, nullptr);
            observed.publish(outcome::poll_returned);
            return status;
        });
        observed.first.wait(outcome::pending);
        const bool callback_parked = observed.first.load() == outcome::sink_entered;
        const auto while_delivering = khaoz_gpu_timestamp_try_resolve(device.id, pool, &read, &result, nullptr);
        observed.release = true;
        observed.release.notify_all();
        ok(delivery.get());
        CHECK(callback_parked);
        ok(while_delivering);
        CHECK(result.status == abi_u32(KHAOZ_GPU_TIMESTAMP_PENDING));
        CHECK(tick == 17);
        CHECK(observed.delivered.load());
    }

    TEST_CASE("EarlierCompletionRemainsReadableWhileTheDriverAdmitsAnIndependentSubmit") {
        headless device;
        const wait_control control;
        const auto fence = device.fence();
        const auto first = device.recording();
        ok(khaoz_gpu_commands_end(device.id, first, nullptr));
        ok(khaoz_gpu_submit(device.id, first, &fence, 1, nullptr));
        uint32_t drained{};
        ok(khaoz_gpu_device_wait(device.id, forever, &drained, nullptr));
        REQUIRE(drained == 1);
        const auto later = device.recording();
        ok(khaoz_gpu_commands_end(device.id, later, nullptr));

        control.invoke(gpu_fixture_command::hold_submit);
        auto submission =
            std::async(std::launch::async, [&] { return khaoz_gpu_submit(device.id, later, nullptr, 0, nullptr); });
        control.invoke(gpu_fixture_command::await_submit);
        uint32_t signaled{};
        const auto status = khaoz_gpu_fence_signaled(device.id, fence, &signaled, nullptr);
        control.invoke(gpu_fixture_command::release_submit);
        ok(submission.get());

        ok(status);
        CHECK(signaled == 1);
        device.verify_and_close();
    }

    TEST_CASE("OrdinaryMapReturnsWhileALaterSubmitHoldsTheDevice") {
        using khaoz::gpu::abi_u32;
        headless device;
        wait_control control;
        const auto source = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_VERTEX));
        const auto target = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_STAGING));
        const auto first = device.recording();
        const uint32_t expected = 0x12345678;
        ok(khaoz_gpu_commands_update_buffer(device.id, first, source, 0, &expected, sizeof(expected), nullptr));
        ok(khaoz_gpu_commands_copy_buffer(device.id, first, source, 0, target, 0, sizeof(expected), nullptr));
        ok(khaoz_gpu_commands_end(device.id, first, nullptr));
        ok(khaoz_gpu_submit(device.id, first, nullptr, 0, nullptr));
        const auto later = device.recording();
        ok(khaoz_gpu_commands_end(device.id, later, nullptr));

        void* mapped{};
        control.invoke(gpu_fixture_command::hold_blocking_wait);
        auto mapping = std::async(std::launch::async, [&] {
            return khaoz_gpu_buffer_map(device.id, target, abi_u32(KHAOZ_GPU_MAP_READ), &mapped, nullptr);
        });
        control.invoke(gpu_fixture_command::await_blocking_wait);
        control.invoke(gpu_fixture_command::hold_submit);
        auto submission =
            std::async(std::launch::async, [&] { return khaoz_gpu_submit(device.id, later, nullptr, 0, nullptr); });
        control.invoke(gpu_fixture_command::await_submit);
        control.invoke(gpu_fixture_command::release_blocking_wait);
        const auto map_result = mapping.get();
        control.invoke(gpu_fixture_command::release_submit);
        ok(submission.get());
        ok(map_result);
        REQUIRE(mapped != nullptr);
        CHECK(*static_cast<const uint32_t*>(mapped) == expected);
        ok(khaoz_gpu_buffer_unmap(device.id, target, nullptr));
        device.verify_and_close();
    }

    TEST_CASE("ValidationSinkRunsOutsideSubmissionLock") {
        struct delivery {
            std::promise<void> entered;
            std::shared_future<void> resume;
            khaoz_gpu_handle device{};
            int32_t message_id{};
            khaoz_status nested_status{};
            khaoz_gpu_refusal nested_refusal{};
        };
        std::promise<void> resume;
        delivery message{std::promise<void>{}, resume.get_future().share()};
        auto entered = message.entered.get_future();
        const wait_control control;

        auto request = headless_request();
        request.validation_context = &message;
        request.validation_sink = [](void* context, uint32_t, int32_t id, const char* name, const char*) {
            if (name == nullptr || std::string_view{name} != "KE-fixture-message")
                return;
            auto& delivered = *static_cast<delivery*>(context);
            delivered.message_id = id;
            delivered.entered.set_value();
            delivered.resume.wait();
            const khaoz_gpu_buffer_desc desc{sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, 16,
                                             khaoz::gpu::abi_u32(KHAOZ_GPU_BUFFER_VERTEX)};
            khaoz_gpu_handle buffer{};
            delivered.nested_status =
                khaoz_gpu_buffer_create(delivered.device, &desc, &buffer, &delivered.nested_refusal);
        };
        headless device(request);
        message.device = device.id;
        const auto list = device.recording();
        ok(khaoz_gpu_commands_end(device.id, list, nullptr));
        control.invoke(gpu_fixture_command::report_during_submit);
        auto submission =
            std::async(std::launch::async, [&] { return khaoz_gpu_submit(device.id, list, nullptr, 0, nullptr); });

        entered.get();
        khaoz_gpu_device_info info{};
        const auto describe = describe_device(device.id, &info, nullptr);
        resume.set_value();
        ok(submission.get());
        ok(describe);
        CHECK(info.validation_errors == 1);
        CHECK(message.message_id == 42);
        CHECK(message.nested_status == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(message.nested_refusal.reason == khaoz::gpu::abi_u32(KHAOZ_GPU_REASON_VALIDATION_REENTRY));
        CHECK(message.nested_refusal.subject == device.id);
        ok(khaoz_gpu_device_destroy(device.id, nullptr));
        device.id = 0;
    }
}
#endif
