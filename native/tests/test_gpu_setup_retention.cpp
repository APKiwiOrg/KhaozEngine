#include "gpu/abi_u32.hpp"
#include "gpu_wait_control.hpp"

#include <array>

namespace {
using khaoz::gpu::abi_u32;
using namespace khaoz::gpu::test;

khaoz_gpu_device_desc sync_request() {
    auto request = headless_request();
    request.validation = abi_u32(KHAOZ_GPU_VALIDATION_SYNC);
    return request;
}

khaoz_gpu_handle queue_texture_clear(const headless& gpu, const wait_control& control) {
    control.invoke(gpu_fixture_command::observe_setup_texture);
    constexpr uint32_t usage = abi_u32(KHAOZ_GPU_TEXTURE_RENDER_TARGET) | abi_u32(KHAOZ_GPU_TEXTURE_SAMPLED);
    const khaoz_gpu_texture_desc desc{
        sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, 1, 1, 1, 1, abi_u32(KHAOZ_GPU_FORMAT_RGBA8_UNORM), usage, 1, 0};
    const auto texture = gpu.texture(desc);
    const auto setup = control.setup_texture_state();
    REQUIRE(setup.clear_recorded);
    REQUIRE_FALSE(setup.submitted);
    return texture;
}

void queue_texture_upload(const headless& gpu, const wait_control& control, khaoz_gpu_handle texture) {
    constexpr std::array<uint8_t, 4> pixel{13, 79, 151, 255};
    const khaoz_gpu_texture_region region{sizeof(region), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0, 0, 0, 1, 1};
    ok(khaoz_gpu_texture_update(gpu.id, texture, &region, pixel.data(), static_cast<uint32_t>(pixel.size()), nullptr));
    const auto setup = control.setup_texture_state();
    REQUIRE(setup.upload_recorded);
    REQUIRE_FALSE(setup.submitted);
}

khaoz_gpu_handle submit_empty(const headless& gpu) {
    const auto commands = gpu.recording();
    const auto fence = gpu.fence();
    ok(khaoz_gpu_commands_end(gpu.id, commands, nullptr));
    ok(khaoz_gpu_submit(gpu.id, commands, &fence, 1, nullptr));
    return fence;
}

uint32_t wait(const headless& gpu, uint64_t timeout) {
    uint32_t completed{};
    ok(khaoz_gpu_device_wait(gpu.id, timeout, &completed, nullptr));
    return completed;
}

uint32_t signaled(const headless& gpu, khaoz_gpu_handle fence) {
    uint32_t result{};
    ok(khaoz_gpu_fence_signaled(gpu.id, fence, &result, nullptr));
    return result;
}

void revoke(const headless& gpu, khaoz_gpu_handle resource) {
    ok(khaoz_gpu_resource_destroy(gpu.id, resource, nullptr));
    khaoz_gpu_refusal refusal{};
    REQUIRE(khaoz_gpu_resource_destroy(gpu.id, resource, &refusal) == KHAOZ_ERROR_STALE_HANDLE);
    CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_STALE));
    CHECK(refusal.subject == resource);
}

} // namespace

TEST_SUITE("GpuWait") {
    TEST_CASE("DisposedTextureSurvivesUnsubmittedSetupAndRetiresAfterCompletion") {
        const wait_control control;
        control.invoke(gpu_fixture_command::require_sync_validation);
        headless gpu{sync_request()};
        const auto earlier = submit_empty(gpu);
        REQUIRE(wait(gpu, forever) == 1);
        REQUIRE(signaled(gpu, earlier) == 1);

        const auto texture = queue_texture_clear(gpu, control);
        queue_texture_upload(gpu, control, texture);
        bool revoke_before_submit = false;
        SUBCASE("revoked while setup is unsubmitted") { revoke_before_submit = true; }
        SUBCASE("revoked while setup is held") {}
        if (revoke_before_submit)
            revoke(gpu, texture);
        ok(khaoz_gpu_resource_destroy(gpu.id, earlier, nullptr));
        const auto open = control.setup_texture_state();
        REQUIRE(open.live);
        REQUIRE_FALSE(open.submitted);

        const auto frame = submit_empty(gpu);
        REQUIRE(control.setup_texture_state().submitted);
        if (!revoke_before_submit)
            revoke(gpu, texture);
        CHECK(signaled(gpu, frame) == 0);
        CHECK(wait(gpu, 0) == 0);
        REQUIRE(control.setup_texture_state().live);

        REQUIRE(wait(gpu, forever) == 1);
        CHECK(signaled(gpu, frame) == 1);
        CHECK_FALSE(control.setup_texture_state().live);
        gpu.verify_and_close();
    }

    TEST_CASE("DisposedTextureWithUnsubmittedSetupRetiresOnTeardown") {
        const wait_control control;
        control.invoke(gpu_fixture_command::require_sync_validation);
        headless gpu{sync_request()};
        const auto texture = queue_texture_clear(gpu, control);
        revoke(gpu, texture);
        REQUIRE(control.setup_texture_state().live);

        gpu.verify_and_close();
        const auto closed = control.setup_texture_state();
        CHECK_FALSE(closed.submitted);
        CHECK_FALSE(closed.live);
    }

    TEST_CASE("DisposedBufferSurvivesItsDeviceUpdateAndRetiresAfterCompletion") {
        const wait_control control;
        control.invoke(gpu_fixture_command::require_sync_validation);
        headless gpu{sync_request()};
        const auto buffer = gpu.buffer(abi_u32(KHAOZ_GPU_BUFFER_VERTEX));
        control.invoke(gpu_fixture_command::observe_upload_target);
        constexpr uint32_t bytes = 0x19305a72;
        ok(khaoz_gpu_buffer_update(gpu.id, buffer, 4, &bytes, sizeof(bytes), nullptr));
        REQUIRE(control.upload_target_state() == 1);
        REQUIRE(wait(gpu, 0) == 0);

        revoke(gpu, buffer);
        REQUIRE(control.upload_target_state() == 1);
        REQUIRE(wait(gpu, forever) == 1);
        CHECK(control.upload_target_state() == 2);
        gpu.verify_and_close();
    }
}
