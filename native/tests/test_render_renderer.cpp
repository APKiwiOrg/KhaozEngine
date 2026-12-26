#include "khaoz/khaoz_render.h"
#include "render_program_fixture.hpp"

#include <thread>

using khaoz::gpu::test::headless;
using khaoz::gpu::test::ok;

namespace {

khaoz_render_renderer_desc request(khaoz_gpu_handle device = 0) {
    return {sizeof(khaoz_render_renderer_desc),
            KHAOZ_RENDER_DESCRIPTOR_VERSION,
            device,
            KHAOZ_GPU_BACKEND_VULKAN,
            1,
            {KHAOZ_GPU_FORMAT_RGBA8_UNORM},
            KHAOZ_RENDER_NO_DEPTH,
            1,
            0,
            0};
}

khaoz_renderer_token create_renderer(khaoz_gpu_handle device) {
    const auto desc = request(device);
    khaoz_renderer_token renderer{};
    ok(khaoz_render_renderer_create(&desc, &renderer, nullptr));
    return renderer;
}

} // namespace

TEST_SUITE("RenderAbi") {
    TEST_CASE("CreateRefusesTruncatedDescriptor") {
        alignas(khaoz_render_renderer_desc) const uint32_t size = sizeof(uint32_t);
        const void* bytes = &size;
        const auto* truncated = static_cast<const khaoz_render_renderer_desc*>(bytes);
        khaoz_renderer_token renderer = 1;
        khaoz_render_refusal refusal{};
        CHECK(khaoz_render_renderer_create(truncated, &renderer, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_RENDER_REASON_DESCRIPTOR_SIZE);
        CHECK(refusal.descriptor_value == size);
        CHECK(renderer == 0);
    }

    TEST_CASE("CreateRefusesUnsupportedDescriptorVersion") {
        auto desc = request();
        ++desc.version;
        khaoz_renderer_token renderer = 1;
        khaoz_render_refusal refusal{};
        CHECK(khaoz_render_renderer_create(&desc, &renderer, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_RENDER_REASON_DESCRIPTOR_VERSION);
        CHECK(refusal.descriptor_value == desc.version);
        CHECK(renderer == 0);
    }
    TEST_CASE("CreateRefusesUnknownBackend") {
        auto desc = request();
        desc.backend = UINT32_MAX;
        khaoz_renderer_token renderer = 1;
        khaoz_render_refusal refusal{};
        CHECK(khaoz_render_renderer_create(&desc, &renderer, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_RENDER_REASON_DESCRIPTOR_BACKEND);
        CHECK(refusal.descriptor_value == desc.backend);
        CHECK(renderer == 0);
    }
}

TEST_SUITE("RenderDevice") {
    TEST_CASE("RendererRoundTripsOnLiveDevice") {
        headless device;
        const auto desc = request(device.id);
        khaoz_renderer_token renderer{};
        khaoz_render_refusal refusal{};
        refusal.reason = KHAOZ_RENDER_REASON_DEVICE_KIND;
        refusal.device = device.id;
        ok(khaoz_render_renderer_create(&desc, &renderer, &refusal));
        CHECK(renderer != 0);
        CHECK(refusal.reason == KHAOZ_RENDER_REASON_NONE);
        CHECK(refusal.device == 0);

        refusal = {};
        refusal.reason = KHAOZ_RENDER_REASON_RENDERER_STALE;
        refusal.renderer = renderer;
        ok(khaoz_render_renderer_destroy(renderer, &refusal));
        CHECK(refusal.reason == KHAOZ_RENDER_REASON_NONE);
        CHECK(refusal.renderer == 0);
        device.verify_and_close();
    }

    TEST_CASE("CreateRefusesStaleDeviceToken") {
        headless device;
        const auto desc = request(device.id);
        device.verify_and_close();

        khaoz_renderer_token renderer = 1;
        khaoz_render_refusal refusal{};
        CHECK(khaoz_render_renderer_create(&desc, &renderer, &refusal) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(refusal.reason == KHAOZ_RENDER_REASON_DEVICE_STALE);
        CHECK(refusal.device == desc.device);
        CHECK(renderer == 0);
    }

    TEST_CASE("CreateRefusesGpuResourceAsDevice") {
        headless device;
        const auto buffer = device.buffer(KHAOZ_GPU_BUFFER_VERTEX);
        const auto desc = request(buffer);

        khaoz_renderer_token renderer = 1;
        khaoz_render_refusal refusal{};
        CHECK(khaoz_render_renderer_create(&desc, &renderer, &refusal) == KHAOZ_ERROR_WRONG_KIND);
        CHECK(refusal.reason == KHAOZ_RENDER_REASON_DEVICE_KIND);
        CHECK(refusal.device == buffer);
        CHECK(renderer == 0);
        device.verify_and_close();
    }

    TEST_CASE("DestroyRefusesDeviceTokenAsRenderer") {
        headless device;
        khaoz_render_refusal refusal{};
        CHECK(khaoz_render_renderer_destroy(device.id, &refusal) == KHAOZ_ERROR_WRONG_KIND);
        CHECK(refusal.reason == KHAOZ_RENDER_REASON_RENDERER_KIND);
        CHECK(refusal.renderer == device.id);
        device.verify_and_close();
    }

    TEST_CASE("DoubleDestroyCannotRetireReplacement") {
        headless device;
        const auto renderer = create_renderer(device.id);
        ok(khaoz_render_renderer_destroy(renderer, nullptr));

        khaoz_render_refusal refusal{};
        CHECK(khaoz_render_renderer_destroy(renderer, &refusal) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(refusal.reason == KHAOZ_RENDER_REASON_RENDERER_STALE);
        CHECK(refusal.renderer == renderer);

        const auto replacement = create_renderer(device.id);
        CHECK(replacement != renderer);
        CHECK(khaoz_render_renderer_destroy(renderer, &refusal) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(refusal.reason == KHAOZ_RENDER_REASON_RENDERER_STALE);
        CHECK(refusal.renderer == renderer);
        ok(khaoz_render_renderer_destroy(replacement, nullptr));
        device.verify_and_close();
    }

    TEST_CASE("DestroyRefusesAnotherThread") {
        headless device;
        const auto renderer = create_renderer(device.id);
        khaoz_render_refusal refusal{};
        khaoz_status status{};
        std::thread other([&] { status = khaoz_render_renderer_destroy(renderer, &refusal); });
        other.join();

        CHECK(status == KHAOZ_ERROR_WRONG_OWNER);
        CHECK(refusal.reason == KHAOZ_RENDER_REASON_WRONG_THREAD);
        CHECK(refusal.device == device.id);
        CHECK(refusal.renderer == renderer);
        ok(khaoz_render_renderer_destroy(renderer, nullptr));
        device.verify_and_close();
    }

    TEST_CASE("RenderersOnOneDeviceHaveIndependentLifetimes") {
        headless device;
        const auto first = create_renderer(device.id);
        const auto second = create_renderer(device.id);
        CHECK(first != second);

        ok(khaoz_render_renderer_destroy(first, nullptr));
        khaoz_render_refusal refusal{};
        CHECK(khaoz_render_renderer_destroy(first, &refusal) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(refusal.reason == KHAOZ_RENDER_REASON_RENDERER_STALE);
        CHECK(refusal.renderer == first);
        ok(khaoz_render_renderer_destroy(second, nullptr));
        device.verify_and_close();
    }

    TEST_CASE("RendererWithAProgramCanBeDestroyedAfterDeviceTeardown") {
        headless device;
        const auto renderer = create_renderer(device.id);
        static_cast<void>(khaoz::render::test::resolve_program(renderer));
        khaoz_render_refusal refusal{};
        refusal.reason = KHAOZ_RENDER_REASON_DEVICE_STALE;
        refusal.descriptor_value = 1;
        refusal.device = device.id;
        refusal.renderer = renderer;
        device.verify_and_close();

        ok(khaoz_render_renderer_destroy(renderer, &refusal));
        CHECK(refusal.reason == KHAOZ_RENDER_REASON_NONE);
        CHECK(refusal.descriptor_value == 0);
        CHECK(refusal.device == 0);
        CHECK(refusal.renderer == 0);
    }
}
