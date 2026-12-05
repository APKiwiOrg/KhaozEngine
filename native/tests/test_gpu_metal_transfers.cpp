#include "gpu/metal/api.hpp"
#include "gpu_metal_event_gate.hpp"
#include "gpu_metal_fixture.hpp"

#include <array>
#include <cstring>
#include <future>

using namespace khaoz::gpu;
using namespace khaoz::gpu::test;
using namespace khaoz::metal;

namespace khaoz::metal {

class texture_setup_test_access {
  public:
    static NS::SharedPtr<MTL::CommandBuffer> pending_commands(const device& adapter) {
        return adapter.setup_.work ? adapter.setup_.work->commands : NS::SharedPtr<MTL::CommandBuffer>{};
    }
};

} // namespace khaoz::metal

namespace {

constexpr auto read_mode = abi_u32(KHAOZ_GPU_MAP_READ);
constexpr auto write_mode = abi_u32(KHAOZ_GPU_MAP_WRITE);
constexpr auto staging_usage = abi_u32(KHAOZ_GPU_TEXTURE_STAGING);
constexpr auto sampled_usage = abi_u32(KHAOZ_GPU_TEXTURE_SAMPLED);
constexpr uint32_t pixel = 0xff1256c0;

khaoz_gpu_handle image(const metal_fixture& device, uint32_t usage) {
    auto desc = record<khaoz_gpu_texture_desc>();
    desc.width = 3;
    desc.height = 2;
    desc.array_layers = desc.mip_levels = desc.sample_count = 1;
    desc.format = abi_u32(KHAOZ_GPU_FORMAT_RGBA8_UNORM);
    desc.usage = usage;
    khaoz_gpu_handle id{};
    ok(khaoz_gpu_texture_create(device.owner, &desc, &id, nullptr));
    return id;
}

khaoz_gpu_texture_region first_texel() {
    auto region = record<khaoz_gpu_texture_region>();
    region.width = region.height = 1;
    return region;
}

uint32_t first_word(const void* data) {
    uint32_t value{};
    std::memcpy(&value, data, sizeof(value));
    return value;
}

} // namespace

TEST_SUITE("GpuMetal") {
    TEST_CASE("MetalResolvesMultisampledColorAndPreservesTheSource") {
        const metal_fixture device;
        auto desc = record<khaoz_gpu_texture_desc>();
        desc.width = 3;
        desc.height = 2;
        desc.array_layers = desc.mip_levels = 1;
        desc.sample_count = 4;
        desc.format = abi_u32(KHAOZ_GPU_FORMAT_RGBA8_UNORM);
        desc.usage = abi_u32(KHAOZ_GPU_TEXTURE_RENDER_TARGET);

        khaoz_gpu_handle multisampled{};
        ok(khaoz_gpu_texture_create(device.owner, &desc, &multisampled, nullptr));
        const auto resolved = image(device, desc.usage);
        const auto resolved_again = image(device, desc.usage);
        const auto staging = image(device, staging_usage);
        auto attachments = record<khaoz_gpu_framebuffer_desc>();
        attachments.colors = &multisampled;
        attachments.color_count = 1;
        khaoz_gpu_handle framebuffer{};
        ok(khaoz_gpu_framebuffer_create(device.owner, &attachments, &framebuffer, nullptr));
        const auto list = device.list();
        ok(khaoz_gpu_commands_begin(device.owner, list, nullptr));
        ok(khaoz_gpu_commands_set_framebuffer(device.owner, list, framebuffer, nullptr, nullptr));
        auto clear = record<khaoz_gpu_color_clear_desc>();
        clear.red = clear.alpha = 1;
        ok(khaoz_gpu_commands_clear_color(device.owner, list, &clear, nullptr));

        ok(khaoz_gpu_commands_end(device.owner, list, nullptr));
        ok(khaoz_gpu_submit(device.owner, list, nullptr, 0, nullptr));
        ok(khaoz_gpu_commands_begin(device.owner, list, nullptr));
        ok(khaoz_gpu_commands_set_framebuffer(device.owner, list, framebuffer, nullptr, nullptr));
        clear.red = 0;
        clear.green = 1;
        ok(khaoz_gpu_commands_clear_color(device.owner, list, &clear, nullptr));

        auto resolve = record<khaoz_gpu_texture_resolve_desc>();
        resolve.source = multisampled;
        resolve.destination = resolved;
        resolve.preserve_source = 1;
        ok(khaoz_gpu_commands_resolve_texture(device.owner, list, &resolve, nullptr));
        resolve.destination = resolved_again;
        resolve.preserve_source = 0;
        ok(khaoz_gpu_commands_resolve_texture(device.owner, list, &resolve, nullptr));
        ok(khaoz_gpu_commands_copy_texture(device.owner, list, resolved_again, staging, nullptr, nullptr));
        ok(khaoz_gpu_commands_end(device.owner, list, nullptr));
        ok(khaoz_gpu_submit(device.owner, list, nullptr, 0, nullptr));

        khaoz_gpu_texture_mapping mapped{};
        ok(khaoz_gpu_texture_try_map(device.owner, staging, 0, read_mode, &mapped, nullptr));
        REQUIRE(mapped.data != nullptr);
        CHECK(first_word(mapped.data) == 0xff0000ffu);
        ok(khaoz_gpu_texture_unmap(device.owner, staging, nullptr));
    }

    TEST_CASE("MetalStagingTextureWritesAreVisibleWithPackedPitches") {
        const metal_fixture device;
        const auto staging = image(device, staging_usage);
        const auto region = first_texel();
        ok(khaoz_gpu_texture_update(device.owner, staging, &region, &pixel, sizeof(pixel), nullptr));
        khaoz_gpu_texture_mapping mapped{};
        ok(khaoz_gpu_texture_try_map(device.owner, staging, 0, read_mode, &mapped, nullptr));
        REQUIRE(mapped.data != nullptr);
        CHECK(mapped.row_pitch == 12);
        CHECK(mapped.size_bytes == 24);
        CHECK(first_word(mapped.data) == pixel);
        ok(khaoz_gpu_texture_unmap(device.owner, staging, nullptr));
    }

    TEST_CASE("MetalCombinedDepthStagingExposesFivePackedBytesPerTexel") {
        const metal_fixture device;
        auto desc = record<khaoz_gpu_texture_desc>();
        desc.width = 3;
        desc.height = 2;
        desc.array_layers = desc.mip_levels = desc.sample_count = 1;
        desc.format = abi_u32(KHAOZ_GPU_FORMAT_D32_FLOAT_S8_UINT);
        desc.usage = staging_usage;
        khaoz_gpu_handle staging{};
        ok(khaoz_gpu_texture_create(device.owner, &desc, &staging, nullptr));
        auto region = first_texel();
        region.x = region.y = 1;
        constexpr std::array<std::byte, 5> payload{std::byte{14}, std::byte{61}, std::byte{28}, std::byte{47},
                                                   std::byte{250}};
        ok(khaoz_gpu_texture_update(device.owner, staging, &region, payload.data(), payload.size(), nullptr));
        khaoz_gpu_texture_mapping mapped{};
        ok(khaoz_gpu_texture_try_map(device.owner, staging, 0, read_mode, &mapped, nullptr));
        REQUIRE(mapped.data != nullptr);
        CHECK(mapped.row_pitch == 15);
        CHECK(mapped.size_bytes == 30);
        CHECK(std::memcmp(static_cast<const std::byte*>(mapped.data) + 20, payload.data(), payload.size()) == 0);
        ok(khaoz_gpu_texture_unmap(device.owner, staging, nullptr));
    }

    TEST_CASE("MetalCombinedDepthTransferRefusalIdentifiesThePrivatePlane") {
        const metal_fixture device;
        auto desc = record<khaoz_gpu_texture_desc>();
        desc.width = desc.height = 2;
        desc.array_layers = desc.mip_levels = desc.sample_count = 1;
        desc.format = abi_u32(KHAOZ_GPU_FORMAT_D32_FLOAT_S8_UINT);
        desc.usage = abi_u32(KHAOZ_GPU_TEXTURE_DEPTH_STENCIL);
        khaoz_gpu_handle native{};
        ok(khaoz_gpu_texture_create(device.owner, &desc, &native, nullptr));
        desc.usage = staging_usage;
        khaoz_gpu_handle staging{};
        ok(khaoz_gpu_texture_create(device.owner, &desc, &staging, nullptr));

        khaoz_gpu_refusal refusal{};
        khaoz_status status{};
        SUBCASE("Private upload") {
            constexpr std::array<std::byte, 5> payload{};
            const auto region = first_texel();
            status = khaoz_gpu_texture_update(device.owner, native, &region, payload.data(), payload.size(), &refusal);
        }
        SUBCASE("Staging upload") {
            const auto list = device.list();
            ok(khaoz_gpu_commands_begin(device.owner, list, nullptr));
            status = khaoz_gpu_commands_copy_texture(device.owner, list, staging, native, nullptr, &refusal);
        }
        SUBCASE("Private readback") {
            const auto list = device.list();
            ok(khaoz_gpu_commands_begin(device.owner, list, nullptr));
            status = khaoz_gpu_commands_copy_texture(device.owner, list, native, staging, nullptr, &refusal);
        }
        CHECK(status == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_TEXTURE_FORMAT_USAGE));
        CHECK(refusal.subject == native);
        CHECK(refusal.invalid_value == abi_u32(KHAOZ_GPU_FORMAT_D32_FLOAT_S8_UINT));
        CHECK(refusal.required_usage == abi_u32(KHAOZ_GPU_TEXTURE_DEPTH_STENCIL));
    }

    TEST_CASE("MetalStagingTextureExcludesMapsCopiesAndSubmission") {
        const metal_fixture device;
        const auto source = image(device, sampled_usage);
        const auto staging = image(device, staging_usage);
        const auto list = device.list();
        const auto fence = device.fence();
        const auto region = first_texel();
        khaoz_gpu_texture_mapping mapped{};
        khaoz_gpu_refusal refusal{};
        ok(khaoz_gpu_commands_begin(device.owner, list, nullptr));
        ok(khaoz_gpu_commands_copy_texture(device.owner, list, source, staging, nullptr, nullptr));
        ok(khaoz_gpu_texture_try_map(device.owner, staging, 0, write_mode, &mapped, nullptr));
        REQUIRE(mapped.data != nullptr);

        CHECK(khaoz_gpu_texture_try_map(device.owner, staging, fence, read_mode, &mapped, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_ALREADY_MAPPED));
        CHECK(refusal.existing_map_mode == write_mode);
        CHECK(refusal.requested_map_mode == read_mode);
        CHECK(refusal.subject == staging);
        CHECK(mapped.data == nullptr);

        CHECK(khaoz_gpu_texture_update(device.owner, staging, &region, &pixel, sizeof(pixel), &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_USED_WHILE_MAPPED));
        CHECK(refusal.existing_map_mode == write_mode);
        CHECK(refusal.subject == staging);

        CHECK(khaoz_gpu_commands_copy_texture(device.owner, list, source, staging, nullptr, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_USED_WHILE_MAPPED));
        CHECK(refusal.subject == staging);
        ok(khaoz_gpu_commands_end(device.owner, list, nullptr));
        CHECK(khaoz_gpu_submit(device.owner, list, &fence, 1, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_USED_WHILE_MAPPED));
        CHECK(refusal.subject == staging);
        ok(khaoz_gpu_texture_unmap(device.owner, staging, nullptr));
        ok(khaoz_gpu_submit(device.owner, list, &fence, 1, nullptr));
    }

    TEST_CASE("MetalFencedTextureMapsDeclineAnOccupiedGateAndResetTarget") {
        const metal_fixture device;
        const auto source = image(device, sampled_usage);
        const auto staging = image(device, staging_usage);
        const auto list = device.list();
        const auto fence = device.fence();
        const auto candidate = device_for(device.owner);
        const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
        shared_event_gate gate(candidate->adapter());
        const auto region = first_texel();
        ok(khaoz_gpu_texture_update(device.owner, source, &region, &pixel, sizeof(pixel), nullptr));
        ok(khaoz_gpu_commands_begin(device.owner, list, nullptr));
        list_for(device.owner, list)->work->commands->encodeWait(gate.event.get(), 1);
        ok(khaoz_gpu_commands_copy_texture(device.owner, list, source, staging, nullptr, nullptr));
        ok(khaoz_gpu_commands_end(device.owner, list, nullptr));
        ok(khaoz_gpu_submit(device.owner, list, &fence, 1, nullptr));

        khaoz_gpu_texture_mapping mapped{};
        ok(khaoz_gpu_texture_try_map(device.owner, staging, fence, read_mode, &mapped, nullptr));
        CHECK(mapped.data == nullptr);
        ok(khaoz_gpu_fence_reset(device.owner, fence, nullptr));
        gate.release();
        device.wait();
        ok(khaoz_gpu_texture_try_map(device.owner, staging, fence, read_mode, &mapped, nullptr));
        CHECK(mapped.data == nullptr);

        ok(khaoz_gpu_commands_begin(device.owner, list, nullptr));
        ok(khaoz_gpu_commands_end(device.owner, list, nullptr));
        ok(khaoz_gpu_submit(device.owner, list, &fence, 1, nullptr));
        device.wait();
        const auto unarmed = device.fence();
        {
            const std::lock_guard lock(candidate->state());
            auto attempt = std::async(std::launch::async, [&] {
                return khaoz_gpu_texture_try_map(device.owner, staging, unarmed, read_mode, &mapped, nullptr);
            });
            CHECK(attempt.get() == KHAOZ_OK);
            CHECK(mapped.data == nullptr);
        }
        ok(khaoz_gpu_texture_try_map(device.owner, staging, fence, read_mode, &mapped, nullptr));
        REQUIRE(mapped.data != nullptr);
        CHECK(first_word(mapped.data) == pixel);
        ok(khaoz_gpu_texture_unmap(device.owner, staging, nullptr));
    }

    TEST_CASE("MetalTextureWriteMapDoesNotWaitForUnrelatedGpuWork") {
        const metal_fixture device;
        const auto staging = image(device, staging_usage);
        const auto list = device.list();
        const auto candidate = device_for(device.owner);
        const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
        shared_event_gate gate(candidate->adapter());
        ok(khaoz_gpu_commands_begin(device.owner, list, nullptr));
        list_for(device.owner, list)->work->commands->encodeWait(gate.event.get(), 1);
        ok(khaoz_gpu_commands_end(device.owner, list, nullptr));
        ok(khaoz_gpu_submit(device.owner, list, nullptr, 0, nullptr));

        khaoz_gpu_texture_mapping mapped{};
        ok(khaoz_gpu_texture_try_map(device.owner, staging, 0, write_mode, &mapped, nullptr));
        REQUIRE(mapped.data != nullptr);
        std::memcpy(mapped.data, &pixel, sizeof(pixel));
        ok(khaoz_gpu_texture_unmap(device.owner, staging, nullptr));
        gate.release();
        ok(khaoz_gpu_texture_try_map(device.owner, staging, 0, read_mode, &mapped, nullptr));
        REQUIRE(mapped.data != nullptr);
        CHECK(first_word(mapped.data) == pixel);
        ok(khaoz_gpu_texture_unmap(device.owner, staging, nullptr));
    }

    TEST_CASE("MetalAbandonsPendingTextureSetupOnDeviceDisposal") {
        metal_fixture device;
        const auto source = image(device, sampled_usage);
        const std::weak_ptr<texture> retained = texture_for(device.owner, source);
        const auto region = first_texel();
        ok(khaoz_gpu_texture_update(device.owner, source, &region, &pixel, sizeof(pixel), nullptr));
        const auto adapter = device_for(device.owner);
        const auto pending = texture_setup_test_access::pending_commands(*adapter);
        REQUIRE(pending.get() != nullptr);
        ok(khaoz_gpu_resource_destroy(device.owner, source, nullptr));
        CHECK_FALSE(retained.expired());
        ok(khaoz_gpu_device_destroy(device.owner, nullptr));
        device.owner = 0;
        CHECK(retained.expired());
        CHECK(pending->status() == MTL::CommandBufferStatusNotEnqueued);
    }

    TEST_CASE("MetalPendingTextureUploadSurvivesLateResourceRelease") {
        const metal_fixture device;
        const auto source = image(device, sampled_usage);
        const auto staging = image(device, staging_usage);
        const auto list = device.list();
        const auto region = first_texel();
        constexpr uint32_t prior{};
        ok(khaoz_gpu_texture_update(device.owner, source, &region, &prior, sizeof(prior), nullptr));
        device.wait();
        ok(khaoz_gpu_texture_update(device.owner, source, &region, &pixel, sizeof(pixel), nullptr));
        ok(khaoz_gpu_commands_begin(device.owner, list, nullptr));
        ok(khaoz_gpu_commands_copy_texture(device.owner, list, source, staging, nullptr, nullptr));
        ok(khaoz_gpu_commands_end(device.owner, list, nullptr));
        ok(khaoz_gpu_resource_destroy(device.owner, source, nullptr));
        ok(khaoz_gpu_submit(device.owner, list, nullptr, 0, nullptr));
        khaoz_gpu_texture_mapping mapped{};
        ok(khaoz_gpu_texture_try_map(device.owner, staging, 0, read_mode, &mapped, nullptr));
        REQUIRE(mapped.data != nullptr);
        CHECK(first_word(mapped.data) == pixel);
        ok(khaoz_gpu_texture_unmap(device.owner, staging, nullptr));
    }
}
