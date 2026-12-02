#include "gpu/abi_u32.hpp"
#include "gpu_wait_control.hpp"

#include <future>

namespace {

using khaoz::gpu::abi_u32;
using namespace khaoz::gpu::test;

class parked_texture_map {
  public:
    parked_texture_map() {
        fence = device.fence();
        const auto commands = device.recording();
        ok(khaoz_gpu_commands_end(device.id, commands, nullptr));
        ok(khaoz_gpu_submit(device.id, commands, &fence, 1, nullptr));
        uint32_t completed{};
        ok(khaoz_gpu_device_wait(device.id, forever, &completed, nullptr));
        REQUIRE(completed == 1);

        khaoz_gpu_texture_desc desc{sizeof(desc),
                                    KHAOZ_GPU_DESCRIPTOR_VERSION,
                                    1,
                                    1,
                                    1,
                                    1,
                                    abi_u32(KHAOZ_GPU_FORMAT_RGBA8_UNORM),
                                    abi_u32(KHAOZ_GPU_TEXTURE_STAGING),
                                    1,
                                    0};
        staging = device.texture(desc);
        desc.usage = abi_u32(KHAOZ_GPU_TEXTURE_SAMPLED);
        device.texture(desc);
    }

    auto start() {
        control.invoke(gpu_fixture_command::hold_submit);
        auto pending = std::async(std::launch::async, [this] {
            return khaoz_gpu_texture_try_map(device.id, staging, 0, abi_u32(KHAOZ_GPU_MAP_WRITE), &ordinary, &refusal);
        });
        control.invoke(gpu_fixture_command::await_submit);
        return pending;
    }

    wait_control control;
    headless device;
    khaoz_gpu_handle fence{};
    khaoz_gpu_handle staging{};
    khaoz_gpu_texture_mapping ordinary{};
    khaoz_gpu_refusal refusal{};
};

} // namespace

TEST_SUITE("GpuWait") {
    TEST_CASE("FencedTextureMapWinsWhileOrdinaryMapFlushesSetup") {
        parked_texture_map scene;
        auto pending = scene.start();
        khaoz_gpu_texture_mapping fenced{};
        const auto fenced_status = khaoz_gpu_texture_try_map(scene.device.id, scene.staging, scene.fence,
                                                             abi_u32(KHAOZ_GPU_MAP_READ), &fenced, nullptr);
        scene.control.invoke(gpu_fixture_command::release_submit);
        const auto ordinary_status = pending.get();

        ok(fenced_status);
        REQUIRE(fenced.data != nullptr);
        CHECK(ordinary_status == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(scene.refusal.reason == abi_u32(KHAOZ_GPU_REASON_ALREADY_MAPPED));
        CHECK(scene.refusal.existing_map_mode == abi_u32(KHAOZ_GPU_MAP_READ));
        CHECK(scene.refusal.requested_map_mode == abi_u32(KHAOZ_GPU_MAP_WRITE));
        CHECK(scene.ordinary.data == nullptr);
        ok(khaoz_gpu_texture_unmap(scene.device.id, scene.staging, nullptr));
        scene.device.verify_and_close();
    }

    TEST_CASE("RevokedTextureMapReleasesItsStagingLeaseOutsideTheDeviceGate") {
        parked_texture_map scene;
        auto pending = scene.start();
        const auto revoked = khaoz_gpu_resource_destroy(scene.device.id, scene.staging, nullptr);
        scene.control.invoke(gpu_fixture_command::hold_buffer_destroy);
        scene.control.invoke(gpu_fixture_command::release_submit);
        scene.control.invoke(gpu_fixture_command::await_buffer_destroy);
        uint32_t signaled{};
        const auto observed = khaoz_gpu_fence_signaled(scene.device.id, scene.fence, &signaled, nullptr);
        scene.control.invoke(gpu_fixture_command::release_buffer_destroy);
        const auto ordinary_status = pending.get();

        ok(revoked);
        ok(observed);
        CHECK(signaled == 1);
        CHECK(ordinary_status == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(scene.refusal.reason == abi_u32(KHAOZ_GPU_REASON_STALE));
        CHECK(scene.ordinary.data == nullptr);
        scene.device.verify_and_close();
    }
}
