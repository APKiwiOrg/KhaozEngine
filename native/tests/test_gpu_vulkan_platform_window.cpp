#include "gpu_platform_window.hpp"

#include <SDL3/SDL.h>
#include <doctest/doctest.h>

#include <utility>

extern "C" void ke_test_set_pixel_density(SDL_Window* window, float density);
extern "C" bool SDL_SendWindowEvent(SDL_Window* window, SDL_EventType type, int first, int second);

namespace {
using namespace khaoz::gpu;
using namespace khaoz::gpu::test;

// Turns the loop in the order AppWindow uses.
class window_loop {
  public:
    window_loop() {
        khaoz_platform_result result{};
        REQUIRE(khaoz_platform_window_show(window.handle, 0, &result) == KHAOZ_OK);
        const auto first = turn();
        CHECK(first.generation == 1);
        CHECK(device.snapshot().presents == 1);
        turn();
        turn();
    }

    // Returns the frame the turn recorded into, or an empty snapshot when it rendered nothing.
    khaoz_gpu_presentation_snapshot turn() {
        khaoz::platform::test::pump();
        khaoz_platform_metrics metrics{};
        khaoz_platform_result result{};
        REQUIRE(khaoz_platform_window_metrics(window.handle, &metrics, &result) == KHAOZ_OK);
        const std::pair extent{metrics.drawable_width, metrics.drawable_height};
        const bool minimized = (metrics.flags & abi_u32(KHAOZ_PLATFORM_WINDOW_MINIMIZED)) != 0;
        const bool was_drawable = std::exchange(drawable, !minimized && extent.first > 0 && extent.second > 0);
        if (!drawable)
            return {};
        if (extent != std::exchange(requested, extent))
            device.configure(KHAOZ_GPU_PRESENTATION_FIELD_EXTENT, static_cast<uint32_t>(extent.first),
                             static_cast<uint32_t>(extent.second));
        if (!was_drawable)
            device.present();
        return render();
    }

    khaoz_gpu_presentation_snapshot render() const {
        const auto frame = device.snapshot();
        CHECK((frame.flags & abi_u32(KHAOZ_GPU_PRESENTATION_DRAWABLE)) != 0);
        device.submit(device.record_clear(frame.framebuffer));
        device.present();
        return frame;
    }

    void resize(int32_t width, int32_t height) const {
        khaoz_platform_result result{};
        REQUIRE(khaoz_platform_window_set_size(window.handle, width, height, &result) == KHAOZ_OK);
    }

    void event(SDL_EventType type) const {
        SDL_Event event{};
        event.window.type = type;
        event.window.windowID = SDL_GetWindowID(window.native);
        REQUIRE(SDL_PushEvent(&event));
    }

    void minimize(bool minimized) const {
        REQUIRE(SDL_SendWindowEvent(window.native, minimized ? SDL_EVENT_WINDOW_MINIMIZED : SDL_EVENT_WINDOW_RESTORED,
                                    0, 0));
    }

    frame_driver driver;
    khaoz::platform::test::PresentableWindow window;
    opened_window device{driver, true, fake_surface_lease(create_window())};

  private:
    khaoz_platform_window* create_window() {
        khaoz::platform::test::select_driver();
        window.create("window loop");
        // The surface leaves the extent to the swapchain, as Wayland does.
        driver.caps.currentExtent = {UINT32_MAX, UINT32_MAX};
        return window.handle;
    }

    std::pair<int32_t, int32_t> requested;
    bool drawable{};
};
} // namespace

TEST_SUITE("GpuVulkanPlatformWindow") {
    TEST_CASE("PlatformWindowResizeTakesOneGeneration") {
        window_loop loop;
        const auto before = loop.device.snapshot();
        loop.resize(80, 50);
        SUBCASE("the request arrives before the boundary") {}
        SUBCASE("the boundary reads the lease first") { loop.render(); }
        SUBCASE("the same pump delivers an expose") { loop.event(SDL_EVENT_WINDOW_EXPOSED); }
        for (unsigned frame = 0; frame < 4; ++frame)
            loop.turn();
        const auto after = loop.device.snapshot();
        CHECK(after.generation == before.generation + 1);
        CHECK(after.width == 80);
        CHECK(after.height == 50);
    }

    TEST_CASE("PlatformWindowRestorePresentsAtTheLiveExtent") {
        window_loop loop;
        const auto before = loop.device.snapshot();
        uint32_t width = before.width;
        uint32_t height = before.height;
        bool minimizes = true;
        uint64_t recreations = 1;
        SUBCASE("at the same size") {}
        SUBCASE("after losing its pixels") {
            minimizes = false;
            // The lease is not read while there are no pixels, so it sees no change.
            recreations = 0;
        }
        SUBCASE("resized while minimized") {
            width = 80;
            height = 50;
        }
        if (minimizes)
            loop.minimize(true);
        else
            ke_test_set_pixel_density(loop.window.native, 0);
        loop.turn();
        if (width != before.width)
            loop.resize(static_cast<int32_t>(width), static_cast<int32_t>(height));
        loop.turn();
        const auto suspended = loop.device.snapshot();
        CHECK(suspended.presents == before.presents);
        CHECK(suspended.acquisitions == before.acquisitions);
        CHECK(suspended.generation == before.generation);

        if (minimizes)
            loop.minimize(false);
        else
            ke_test_set_pixel_density(loop.window.native, 1);
        const auto first = loop.turn();
        CHECK(first.width == width);
        CHECK(first.height == height);
        CHECK(loop.device.snapshot().presents == before.presents + 1);
        for (unsigned frame = 0; frame < 3; ++frame)
            loop.turn();
        CHECK(loop.device.snapshot().generation == before.generation + recreations);
    }

    TEST_CASE("PlatformWindowIdleKeepsItsGeneration") {
        window_loop loop;
        const auto before = loop.device.snapshot();
        for (unsigned frame = 0; frame < 10; ++frame)
            loop.turn();
        const auto idle = loop.device.snapshot();
        CHECK(idle.presents == before.presents + 10);
        CHECK(idle.generation == before.generation);

        // Every pump that delivers an expose renews the lease, however many arrive together.
        for (unsigned pumped = 1; pumped <= 2; ++pumped) {
            loop.event(SDL_EVENT_WINDOW_EXPOSED);
            loop.event(SDL_EVENT_WINDOW_EXPOSED);
            loop.turn();
            loop.turn();
            CHECK(loop.device.snapshot().generation == before.generation + pumped);
        }
    }
}
