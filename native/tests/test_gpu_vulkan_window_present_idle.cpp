#include "gpu/vulkan/dispatch.hpp"
#include "gpu_opened_window.hpp"
#include "gpu_registry_test_access.hpp"

#include <doctest/doctest.h>

#include <thread>

namespace {

using namespace khaoz::gpu;
using namespace khaoz::gpu::test;
using namespace khaoz::vulkan;

constexpr auto fence_routes =
    abi_u32(KHAOZ_GPU_WINDOW_DEVICE_KHR_PRESENT_FENCE) | abi_u32(KHAOZ_GPU_WINDOW_DEVICE_EXT_PRESENT_FENCE);

uint32_t completion_route(const opened_window& window) {
    khaoz_gpu_presentation_snapshot_v2 snapshot{};
    snapshot.legacy.size = sizeof(snapshot);
    snapshot.legacy.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    REQUIRE(khaoz_gpu_device_read_presentation(window.token, &snapshot.legacy, nullptr) == KHAOZ_OK);
    return snapshot.device_features & (fence_routes | abi_u32(KHAOZ_GPU_WINDOW_DEVICE_PRESENT_QUEUE_IDLE));
}

void draw(const opened_window& window) {
    window.submit(window.record_clear(window.snapshot().framebuffer));
    window.present();
}

void resize(const opened_window& window) {
    const auto shape = window.snapshot();
    window.configure(KHAOZ_GPU_PRESENTATION_FIELD_EXTENT, shape.width + 1, shape.height);
}

bool released(const frame_driver& driver) {
    const auto lifecycle = driver.admission.recorded_lifecycle();
    return std::ranges::find(lifecycle, step::release) != lifecycle.end();
}

} // namespace

TEST_SUITE("GpuVulkanWindowPresentIdle") {
    TEST_CASE("WindowPresentIdleOpensWithoutFencesAndWaitsOnlyBeforeItReleases") {
        frame_driver driver;
        driver.admission.maintenance = false;
        SUBCASE("combined queue") { driver.admission.split = false; }
        SUBCASE("separate present queue") {}
        opened_window window(driver);
        CHECK(completion_route(window) == KHAOZ_GPU_WINDOW_DEVICE_PRESENT_QUEUE_IDLE);
        for (uint32_t frame = 0; frame < frame_driver::image_count * 2; ++frame)
            draw(window);
        CHECK(driver.presented == std::vector<uint32_t>{0, 1, 0, 1});
        CHECK(driver.present_fences.empty());
        CHECK(driver.idle_waits.empty());
        REQUIRE(window.close() == KHAOZ_OK);
        CHECK(driver.idle_waits == std::vector{window_token<VkQueue>(driver.admission.split ? 21u : 20u)});
        CHECK(driver.live_chains.empty());
        CHECK_FALSE(driver.unsafe_release);
    }

    TEST_CASE("WindowPresentIdleRetiresAReplacedSwapchainAfterItsGraphicsWork") {
        frame_driver driver;
        driver.admission.maintenance = false;
        driver.complete_on_submit = false;
        const opened_window window(driver);
        const auto replaced = driver.acquired_chain;
        window.submit(window.record_clear(window.snapshot().framebuffer));
        resize(window);
        window.present();
        CHECK(driver.acquired_chain != replaced);
        CHECK(driver.live_chains.contains(replaced));
        CHECK(driver.idle_waits.empty());
        driver.completed = driver.submitted;
        window.present();
        CHECK_FALSE(driver.live_chains.contains(replaced));
        CHECK(driver.idle_waits.size() == 1);
        CHECK_FALSE(driver.unsafe_release);
        driver.complete_on_submit = true;
    }

    TEST_CASE("WindowPresentIdleReleasesTheSwapchainOfALostSurface") {
        frame_driver driver;
        driver.admission.maintenance = false;
        opened_window window(driver);
        const auto lost = driver.acquired_chain;
        driver.next_present_result = VK_ERROR_SURFACE_LOST_KHR;
        draw(window);
        CHECK((window.snapshot().flags & KHAOZ_GPU_PRESENTATION_SURFACE_LOST) != 0);
        window.present();
        CHECK_FALSE(driver.live_chains.contains(lost));
        CHECK(driver.idle_waits.size() == 1);
        REQUIRE(window.close() == KHAOZ_OK);
        CHECK(driver.idle_waits.size() == 1);
        CHECK_FALSE(driver.unsafe_release);
        CHECK(released(driver));
    }

    TEST_CASE("WindowPresentIdleKeepsTheWindowUntilTheCloseWaitSucceeds") {
        frame_driver driver;
        driver.admission.maintenance = false;
        opened_window window(driver);
        const auto chain = driver.acquired_chain;
        draw(window);
        driver.next_queue_idle = VK_ERROR_OUT_OF_HOST_MEMORY;
        khaoz_gpu_refusal refusal{};
        CHECK(window.close(&refusal) == KHAOZ_ERROR_FAULTED);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE);
        CHECK(refusal.driver_result == VK_ERROR_OUT_OF_HOST_MEMORY);
        REQUIRE(refusal.driver_call != nullptr);
        CHECK(std::string_view{refusal.driver_call} == "vkQueueWaitIdle");
        CHECK(driver.live_chains.contains(chain));
        CHECK_FALSE(released(driver));
        REQUIRE(window.close() == KHAOZ_OK);
        CHECK(driver.live_chains.empty());
        CHECK_FALSE(driver.unsafe_release);
        CHECK(released(driver));
    }

    TEST_CASE("WindowPresentIdleEndsWhenTheDeviceIsLost") {
        frame_driver driver;
        driver.admission.maintenance = false;
        opened_window window(driver);
        draw(window);
        driver.next_queue_idle = VK_ERROR_DEVICE_LOST;
        SUBCASE("while a replaced swapchain retires") {
            resize(window);
            window.present();
            khaoz_gpu_device_info info{};
            REQUIRE(khaoz_gpu_device_describe(window.token, &info, nullptr) == KHAOZ_OK);
            CHECK(info.device_lost != 0);
        }
        SUBCASE("while the window closes") {}
        REQUIRE(window.close() == KHAOZ_OK);
        CHECK(driver.idle_waits.size() == 1);
        CHECK(driver.live_chains.empty());
        CHECK(released(driver));
    }

    TEST_CASE("WindowPresentIdleHoldsTheSubmissionGateOnlyForASharedQueue") {
        frame_driver driver;
        driver.admission.maintenance = false;
        SUBCASE("combined queue") { driver.admission.split = false; }
        SUBCASE("separate present queue") {}
        const opened_window window(driver);
        static bool submission_blocked{};
        submission_blocked = driver.admission.split;
        driver.on_queue_idle = [] {
            const auto owner = device_for(registry_test_access::only_device(registry()));
            bool blocked{};
            std::thread([&] {
                blocked = !owner->submission_gate.try_lock();
                if (!blocked)
                    owner->submission_gate.unlock();
            }).join();
            submission_blocked = blocked;
        };
        draw(window);
        resize(window);
        window.present();
        REQUIRE(driver.idle_waits.size() == 1);
        CHECK(submission_blocked == !driver.admission.split);
    }

    TEST_CASE("WindowPresentFencesNeverWaitForAnIdleQueue") {
        frame_driver driver;
        opened_window window(driver);
        CHECK(completion_route(window) == KHAOZ_GPU_WINDOW_DEVICE_KHR_PRESENT_FENCE);
        const auto replaced = driver.acquired_chain;
        draw(window);
        resize(window);
        draw(window);
        CHECK_FALSE(driver.live_chains.contains(replaced));
        SUBCASE("after a completed close") {}
        SUBCASE("after a lost surface") {
            driver.next_present_result = VK_ERROR_SURFACE_LOST_KHR;
            draw(window);
        }
        REQUIRE(window.close() == KHAOZ_OK);
        CHECK(driver.idle_waits.empty());
        CHECK_FALSE(driver.unsafe_release);
    }
}
