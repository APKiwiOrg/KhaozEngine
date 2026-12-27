#include "gpu/abi_u32.hpp"
#include "gpu_upload_block_case.hpp"
#include "gpu_wait_control.hpp"

#include <array>
#include <atomic>
#include <future>

namespace {
using namespace khaoz::gpu;
using namespace khaoz::gpu::test;

khaoz_gpu_device_desc sync_staging_request() {
    auto request = headless_request();
    request.validation = KHAOZ_GPU_VALIDATION_SYNC;
    return request;
}

khaoz_gpu_handle completed_fence(const headless& gpu) {
    const auto commands = gpu.recording();
    const auto completion = gpu.fence();
    ok(khaoz_gpu_commands_end(gpu.id, commands, nullptr));
    ok(khaoz_gpu_submit(gpu.id, commands, &completion, 1, nullptr));
    uint32_t completed{};
    ok(khaoz_gpu_device_wait(gpu.id, forever, &completed, nullptr));
    REQUIRE(completed == 1);
    return completion;
}

khaoz_gpu_texture_desc staging_depth_description() {
    return {sizeof(khaoz_gpu_texture_desc),     KHAOZ_GPU_DESCRIPTOR_VERSION, 2, 2, 1, 1,
            KHAOZ_GPU_FORMAT_D32_FLOAT_S8_UINT, KHAOZ_GPU_TEXTURE_STAGING,    1, 0};
}

} // namespace

TEST_SUITE("GpuWait") {
    TEST_CASE("VulkanUploadBlocksReturnAfterCompletionOrDiscard") {
        const wait_control control;
        headless gpu(sync_staging_request());
        const upload_block_case uploads(gpu.id);
        const auto base = uploads.capacity();
        const auto first = uploads.begin();
        uploads.record_write(first, 19);
        uploads.submit(first);
        const auto second = uploads.begin();
        const auto abandoned = uploads.begin();
        uploads.record_write(second, 20);
        uploads.record_write(abandoned, 21);
        CHECK(uploads.capacity() - base == 3 * uploads.capacity_per_block);
        uploads.discard(abandoned);
        uploads.discard(second);
        control.complete_submitted_work();
        uint32_t complete{};
        ok(khaoz_gpu_device_wait(gpu.id, forever, &complete, nullptr));
        REQUIRE(complete == 1);
        uploads.expect_bytes(19);
        uploads.expect_three_reusable_blocks();
        gpu.verify_and_close();
    }

    TEST_CASE("RevokedStagingTextureReleasesItsBufferOutsideDeviceLock") {
        const wait_control control;
        headless gpu(sync_staging_request());
        const auto fence = completed_fence(gpu);
        const auto staging = gpu.texture(staging_depth_description());
        const khaoz_gpu_texture_desc sampled{sizeof(sampled),
                                             KHAOZ_GPU_DESCRIPTOR_VERSION,
                                             2,
                                             2,
                                             1,
                                             1,
                                             KHAOZ_GPU_FORMAT_RGBA8_UNORM,
                                             KHAOZ_GPU_TEXTURE_SAMPLED,
                                             1,
                                             0};
        gpu.texture(sampled);

        std::atomic_bool finished{};
        control.invoke(gpu_fixture_command::hold_setup_end);
        auto mapping = std::async(std::launch::async, [&] {
            khaoz_gpu_texture_mapping result{};
            const auto status = khaoz_gpu_texture_try_map(gpu.id, staging, 0, KHAOZ_GPU_MAP_READ, &result, nullptr);
            finished = true;
            control.invoke(gpu_fixture_command::release_setup_end);
            control.invoke(gpu_fixture_command::release_staging_destroy);
            return status;
        });
        control.invoke(gpu_fixture_command::await_setup_end);
        const bool parked = !finished.load();
        uint32_t signaled{};
        if (parked) {
            CHECK(khaoz_gpu_resource_destroy(gpu.id, staging, nullptr) == KHAOZ_OK);
            control.invoke(gpu_fixture_command::hold_staging_destroy);
            control.invoke(gpu_fixture_command::release_setup_end);
            control.invoke(gpu_fixture_command::await_staging_destroy);
            CHECK_FALSE(finished.load());
            CHECK(khaoz_gpu_fence_signaled(gpu.id, fence, &signaled, nullptr) == KHAOZ_OK);
            control.invoke(gpu_fixture_command::release_staging_destroy);
        }
        const auto status = mapping.get();
        CHECK(parked);
        CHECK(signaled == 1);
        CHECK(status == KHAOZ_ERROR_STALE_HANDLE);
        gpu.verify_and_close();
    }

    TEST_CASE("DepthStagingUpdateKeepsFenceAndMapAdmissionAvailable") {
        const wait_control control;
        headless gpu(sync_staging_request());
        const auto fence = completed_fence(gpu);
        const auto staging = gpu.texture(staging_depth_description());
        const khaoz_gpu_texture_region region{sizeof(region), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0, 0, 0, 2, 2};
        const std::array payload{0.125f, 0.25f, 0.5f, 0.75f};

        std::atomic_bool finished{};
        control.invoke(gpu_fixture_command::hold_staging_map);
        auto updating = std::async(std::launch::async, [&] {
            const auto status =
                khaoz_gpu_texture_update(gpu.id, staging, &region, payload.data(), sizeof(payload), nullptr);
            finished = true;
            control.invoke(gpu_fixture_command::release_staging_map);
            return status;
        });
        control.invoke(gpu_fixture_command::await_staging_map);
        const bool parked = !finished.load();
        uint32_t signaled{};
        if (parked) {
            CHECK(khaoz_gpu_fence_signaled(gpu.id, fence, &signaled, nullptr) == KHAOZ_OK);
            if (signaled == 1) {
                khaoz_gpu_texture_mapping result{};
                khaoz_gpu_refusal refusal{};
                CHECK(khaoz_gpu_texture_try_map(gpu.id, staging, 0, KHAOZ_GPU_MAP_READ, &result, &refusal) ==
                      KHAOZ_ERROR_INVALID_ARGUMENT);
                CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_ALREADY_MAPPED));
                CHECK(refusal.subject == staging);
                CHECK(refusal.existing_map_mode == abi_u32(KHAOZ_GPU_MAP_WRITE));
                CHECK(result.data == nullptr);
            }
        }
        control.invoke(gpu_fixture_command::release_staging_map);
        const auto status = updating.get();
        CHECK(parked);
        CHECK(signaled == 1);
        CHECK(status == KHAOZ_OK);
        gpu.verify_and_close();
    }
}
