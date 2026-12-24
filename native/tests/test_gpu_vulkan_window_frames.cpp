#include "gpu_opened_window.hpp"

#include "gpu_framebuffer_fixture.hpp"
#include "gpu_registry_test_access.hpp"

#include <doctest/doctest.h>

#include <cstring>
#include <span>

namespace {

using namespace khaoz::gpu;
using namespace khaoz::gpu::test;
using namespace khaoz::vulkan;
} // namespace

TEST_SUITE("GpuVulkanWindowFrames") {
    TEST_CASE("WindowFrameRecoversFromAnOutOfDateFirstAcquire") {
        frame_driver driver;
        driver.next_acquire_result = VK_ERROR_OUT_OF_DATE_KHR;
        const opened_window window(driver);
        const auto snapshot = window.snapshot();
        CHECK((snapshot.flags & KHAOZ_GPU_PRESENTATION_DRAWABLE) != 0);
        CHECK(snapshot.acquisitions == 1);
        CHECK(driver.destroyed_chains == 1);
    }

    TEST_CASE("WindowFrameBoundsAnOutOfDateReacquireAndOffersAnOrphan") {
        frame_driver driver;
        const opened_window window(driver);
        const auto initial = window.snapshot();
        uint64_t expected_recreations = 1;
        SUBCASE("without a pending resize") {}
        SUBCASE("after applying a pending resize") {
            window.configure(KHAOZ_GPU_PRESENTATION_FIELD_EXTENT, initial.width + 1, initial.height);
            ++expected_recreations;
        }
        driver.next_acquire_result = VK_ERROR_OUT_OF_DATE_KHR;
        driver.on_acquire = [] {
            frame_driver::active->on_acquire = [] {
                frame_driver::active->next_acquire_result = VK_ERROR_OUT_OF_DATE_KHR;
            };
        };
        window.submit(window.record_clear(initial.framebuffer));
        window.present();
        const auto suspended = window.snapshot();
        CHECK(suspended.acquisitions == initial.acquisitions);
        CHECK(suspended.generation == initial.generation + expected_recreations);
        CHECK((suspended.flags & KHAOZ_GPU_PRESENTATION_RECREATE_PENDING) != 0);
        CHECK((suspended.flags & KHAOZ_GPU_PRESENTATION_DRAWABLE) == 0);
        CHECK(suspended.driver_result == VK_ERROR_OUT_OF_DATE_KHR);
        window.submit(window.record_clear(suspended.framebuffer));
        window.present();
        CHECK((window.snapshot().flags & KHAOZ_GPU_PRESENTATION_DRAWABLE) != 0);
    }

    TEST_CASE("WindowFrameSuboptimalAcquireKeepsTheRenderableImage") {
        frame_driver driver;
        driver.next_acquire_result = VK_SUBOPTIMAL_KHR;
        const opened_window window(driver);
        const auto initial = window.snapshot();
        CHECK((initial.flags & KHAOZ_GPU_PRESENTATION_DRAWABLE) != 0);
        CHECK((initial.flags & KHAOZ_GPU_PRESENTATION_RECREATE_PENDING) != 0);
        window.submit(window.record_clear(initial.framebuffer));
        window.present();
        const auto restored = window.snapshot();
        CHECK(restored.presents > initial.presents);
        CHECK(restored.generation > initial.generation);
        CHECK((restored.flags & KHAOZ_GPU_PRESENTATION_RECREATE_PENDING) == 0);
    }

    TEST_CASE("WindowFrameRetirementWaitsForTheMatchingPresent") {
        frame_driver driver;
        SUBCASE("accepted present") {}
        SUBCASE("suboptimal present") { driver.next_present_result = VK_SUBOPTIMAL_KHR; }
        SUBCASE("out-of-date present") { driver.next_present_result = VK_ERROR_OUT_OF_DATE_KHR; }
        const opened_window window(driver);
        const auto initial = window.snapshot();
        const auto expected_present = driver.next_present_result;
        const auto old = driver.acquired_chain;
        const auto writer = window.record_clear(initial.framebuffer);
        window.submit(writer);
        REQUIRE(khaoz_gpu_resource_destroy(window.token, writer, nullptr) == KHAOZ_OK);
        if (driver.next_present_result == VK_SUCCESS)
            window.configure(KHAOZ_GPU_PRESENTATION_FIELD_EXTENT, initial.width + 1, initial.height);
        driver.hold_next_present = true;
        window.present();
        const auto replacement = window.snapshot();
        khaoz_gpu_presentation_snapshot_v2 observation{};
        observation.legacy.size = sizeof(observation);
        observation.legacy.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        REQUIRE(khaoz_gpu_device_read_presentation(window.token, &observation.legacy, nullptr) == KHAOZ_OK);
        CHECK(observation.present_attempts == 1);
        CHECK(observation.present_result == expected_present);
        CHECK(observation.legacy.generation == replacement.generation);
        CHECK(replacement.generation > initial.generation);
        CHECK(driver.completed == driver.submitted);
        CHECK(driver.live_chains.contains(old));
        CHECK(driver.destroyed_views.empty());
        REQUIRE(driver.held_present != VK_NULL_HANDLE);
        CHECK(std::ranges::find(driver.admission.recorded_lifecycle(), step::release) ==
              driver.admission.recorded_lifecycle().end());

        const auto successor = window.record_clear(replacement.framebuffer);
        window.submit(successor);
        window.present();
        CHECK(driver.live_chains.contains(old));
        driver.complete_present();
        window.present();
        CHECK_FALSE(driver.live_chains.contains(old));
        CHECK_FALSE(driver.unsafe_release);
        CHECK(std::ranges::find(driver.admission.recorded_lifecycle(), step::release) ==
              driver.admission.recorded_lifecycle().end());
    }

    TEST_CASE("WindowFramePollFailurePreservesPendingRetirement") {
        frame_driver driver;
        opened_window window(driver);
        const auto initial = window.snapshot();
        const auto retire = [&](uint32_t offset) {
            const auto chain = driver.acquired_chain;
            const auto writer = window.record_clear(initial.framebuffer);
            window.submit(writer);
            REQUIRE(khaoz_gpu_resource_destroy(window.token, writer, nullptr) == KHAOZ_OK);
            driver.hold_next_present = true;
            window.configure(KHAOZ_GPU_PRESENTATION_FIELD_EXTENT, initial.width + offset, initial.height);
            window.present();
            REQUIRE(driver.held_present != VK_NULL_HANDLE);
            return std::pair{chain, driver.held_present};
        };
        const auto [ready, ready_fence] = retire(1);
        const auto [held, held_fence] = retire(2);
        const auto [failed, failed_fence] = retire(3);
        driver.present_fences.at(ready_fence).completed = true;
        driver.fail_next_fence_poll = failed_fence;

        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_device_frame_boundary(window.token, &refusal) == KHAOZ_ERROR_OUT_OF_MEMORY);
        CHECK(refusal.driver_result == VK_ERROR_OUT_OF_HOST_MEMORY);
        CHECK(driver.live_chains.contains(held));
        CHECK(driver.live_chains.contains(failed));
        bool retry_boundary = false;
        SUBCASE("collect again") { retry_boundary = true; }
        SUBCASE("close immediately") {}
        if (retry_boundary) {
            window.present();
            CHECK_FALSE(driver.live_chains.contains(ready));
            driver.present_fences.at(failed_fence).completed = true;
            window.present();
            CHECK_FALSE(driver.live_chains.contains(failed));
            CHECK(driver.live_chains.contains(held));
        }

        CHECK(window.close(&refusal) == KHAOZ_ERROR_FAULTED);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE);
        CHECK(driver.live_chains.contains(held));
        const auto lifecycle = driver.admission.recorded_lifecycle();
        CHECK(std::ranges::find(lifecycle, step::release) == lifecycle.end());
        driver.present_fences.at(held_fence).completed = true;
        if (!retry_boundary)
            driver.present_fences.at(failed_fence).completed = true;
        REQUIRE(window.close() == KHAOZ_OK);
        CHECK(driver.live_chains.empty());
        CHECK_FALSE(driver.unsafe_release);
        CHECK(driver.admission.recorded_lifecycle().back() == step::release);
    }

    TEST_CASE("WindowFrameZeroExtentRestoresAtTheSameSize") {
        frame_driver driver;
        driver.admission.pixels.width = driver.caps.currentExtent.width;
        driver.admission.pixels.height = driver.caps.currentExtent.height;
        const opened_window window(driver);
        const auto initial = window.snapshot();
        SUBCASE("published zero extent") { window.configure(KHAOZ_GPU_PRESENTATION_FIELD_EXTENT, 0, initial.height); }
        bool publish_restore = true;
        SUBCASE("surface zero extent without a restore notification") {
            publish_restore = false;
            driver.caps.currentExtent = {0, 0};
            driver.next_present_result = VK_ERROR_OUT_OF_DATE_KHR;
            window.submit(window.record_clear(initial.framebuffer));
        }
        SUBCASE("host availability sequence") {
            driver.admission.pixels.available = false;
            ++driver.admission.pixels.sequence;
        }
        window.present();
        const auto minimized = window.snapshot();
        CHECK((minimized.flags & KHAOZ_GPU_PRESENTATION_DRAWABLE) == 0);
        CHECK(minimized.width > 0);
        CHECK(minimized.height > 0);
        CHECK(minimized.format == initial.format);
        CHECK(minimized.framebuffer == initial.framebuffer);
        window.submit(window.record_clear(minimized.framebuffer));
        window.present();
        CHECK(window.snapshot().sequence == minimized.sequence);
        CHECK(window.snapshot().acquisitions == initial.acquisitions);

        driver.caps.currentExtent = {initial.width, initial.height};
        if (!driver.admission.pixels.available) {
            driver.admission.pixels.available = true;
            ++driver.admission.pixels.sequence;
        } else if (publish_restore) {
            window.configure(KHAOZ_GPU_PRESENTATION_FIELD_EXTENT, initial.width, initial.height);
        }
        window.present();
        const auto restored = window.snapshot();
        CHECK((restored.flags & KHAOZ_GPU_PRESENTATION_DRAWABLE) != 0);
        CHECK(restored.generation > initial.generation);
        CHECK(restored.width == initial.width);
        CHECK(restored.height == initial.height);
        CHECK(restored.framebuffer == initial.framebuffer);
        CHECK(std::ranges::find(driver.destroyed_views, frame_driver::orphan_view()) != driver.destroyed_views.end());
    }

    TEST_CASE("WindowFrameHiddenHostDoesNotAcquireBeforeItsFirstConfigure") {
        frame_driver driver;
        driver.admission.pixels.available = false;
        const opened_window window(driver);
        const auto hidden = window.snapshot();
        CHECK(hidden.acquisitions == 0);
        CHECK(hidden.framebuffer != 0);
        CHECK((hidden.flags & KHAOZ_GPU_PRESENTATION_DRAWABLE) == 0);
        window.submit(window.record_clear(hidden.framebuffer));
        driver.admission.pixels.available = true;
        ++driver.admission.pixels.sequence;
        window.present();
        const auto configured = window.snapshot();
        CHECK(configured.framebuffer == hidden.framebuffer);
        CHECK(configured.acquisitions > hidden.acquisitions);
        CHECK((configured.flags & KHAOZ_GPU_PRESENTATION_DRAWABLE) != 0);
    }

    TEST_CASE("WindowFrameCoalescesExtentAndVsyncBeforeAcquiring") {
        frame_driver driver;
        driver.caps.currentExtent = {UINT32_MAX, UINT32_MAX};
        const opened_window window(driver);
        const auto initial = window.snapshot();
        window.configure(KHAOZ_GPU_PRESENTATION_FIELD_VSYNC, 0, 0, false);
        window.configure(KHAOZ_GPU_PRESENTATION_FIELD_VSYNC, 0, 0, true);
        window.present();
        CHECK(window.snapshot().generation == initial.generation);

        window.configure(KHAOZ_GPU_PRESENTATION_FIELD_EXTENT, initial.width + 1, initial.height);
        window.configure(KHAOZ_GPU_PRESENTATION_FIELD_VSYNC, 0, 0, false);
        window.configure(KHAOZ_GPU_PRESENTATION_FIELD_EXTENT, initial.width + 2, initial.height + 1);
        window.present();
        const auto applied = window.snapshot();
        CHECK(applied.generation == initial.generation + 1);
        CHECK(applied.width == initial.width + 2);
        CHECK(applied.height == initial.height + 1);
        CHECK((applied.flags & KHAOZ_GPU_PRESENTATION_VSYNC) == 0);
        window.configure(KHAOZ_GPU_PRESENTATION_FIELD_VSYNC, 0, 0, false);
        window.present();
        CHECK(window.snapshot().sequence == applied.sequence);
        window.configure(KHAOZ_GPU_PRESENTATION_FIELD_VSYNC, 0, 0, true);
        window.present();
        CHECK(window.snapshot().generation > applied.generation);
        CHECK((window.snapshot().flags & KHAOZ_GPU_PRESENTATION_VSYNC) != 0);
    }

    TEST_CASE("WindowFrameFailedReplacementNeverReusesTheRetiredOldSwapchain") {
        frame_driver driver;
        const opened_window window(driver);
        const auto initial = window.snapshot();
        const auto old = driver.acquired_chain;
        driver.hold_next_present = true;
        window.submit(window.record_clear(initial.framebuffer));
        driver.next_create_result = VK_ERROR_INITIALIZATION_FAILED;
        window.configure(KHAOZ_GPU_PRESENTATION_FIELD_EXTENT, initial.width + 1, initial.height);
        window.present();
        const auto failed = window.snapshot();
        CHECK((failed.flags & KHAOZ_GPU_PRESENTATION_RECREATE_PENDING) != 0);
        CHECK(failed.acquisitions == initial.acquisitions);
        CHECK(driver.old_chains.back() == old);
        CHECK(driver.live_chains.contains(old));
        window.submit(window.record_clear(failed.framebuffer));
        window.present();
        CHECK(driver.old_chains.back() == VK_NULL_HANDLE);
        CHECK((window.snapshot().flags & KHAOZ_GPU_PRESENTATION_DRAWABLE) != 0);
        driver.complete_present();
        window.present();
        CHECK_FALSE(driver.live_chains.contains(old));
    }

    TEST_CASE("WindowFrameIncompatibleReplacementPreservesTheFramebufferFormat") {
        frame_driver driver;
        const opened_window window(driver);
        const auto initial = window.snapshot();
        driver.admission.window_format = VK_FORMAT_R8G8B8A8_UNORM;
        window.configure(KHAOZ_GPU_PRESENTATION_FIELD_EXTENT, initial.width + 1, initial.height);
        window.present();
        const auto incompatible = window.snapshot();
        CHECK((incompatible.flags & KHAOZ_GPU_PRESENTATION_RECREATE_PENDING) != 0);
        CHECK((incompatible.flags & KHAOZ_GPU_PRESENTATION_DRAWABLE) == 0);
        CHECK(incompatible.format == initial.format);
        driver.admission.window_format = VK_FORMAT_B8G8R8A8_UNORM;
        window.present();
        const auto restored = window.snapshot();
        CHECK((restored.flags & KHAOZ_GPU_PRESENTATION_DRAWABLE) != 0);
        CHECK(restored.framebuffer == initial.framebuffer);
        CHECK(restored.format == initial.format);
    }

    TEST_CASE("WindowFrameSurfaceLossKeepsOffscreenRenderingAndEndsWsi") {
        frame_driver driver;
        SUBCASE("acquire") { driver.next_acquire_result = VK_ERROR_SURFACE_LOST_KHR; }
        SUBCASE("present") { driver.next_present_result = VK_ERROR_SURFACE_LOST_KHR; }
        const bool loss_during_acquire = driver.next_acquire_result != VK_SUCCESS;
        if (loss_during_acquire)
            driver.next_acquire_result = VK_SUCCESS;
        const opened_window window(driver);
        const auto initial = window.snapshot();
        window.submit(window.record_clear(initial.framebuffer));
        if (loss_during_acquire)
            driver.next_acquire_result = VK_ERROR_SURFACE_LOST_KHR;
        khaoz_gpu_refusal notice{};
        REQUIRE(khaoz_gpu_device_frame_boundary(window.token, &notice) == KHAOZ_OK);
        CHECK(notice.reason == KHAOZ_GPU_REASON_WINDOW_SURFACE_LOST);
        CHECK(notice.driver_result == VK_ERROR_SURFACE_LOST_KHR);
        REQUIRE(notice.driver_call != nullptr);
        CHECK(std::string_view{notice.driver_call} ==
              (loss_during_acquire ? "vkAcquireNextImageKHR" : "vkQueuePresentKHR"));
        const auto lost = window.snapshot();
        CHECK((lost.flags & KHAOZ_GPU_PRESENTATION_SURFACE_LOST) != 0);
        CHECK((lost.flags & KHAOZ_GPU_PRESENTATION_DRAWABLE) == 0);
        CHECK(lost.driver_result == VK_ERROR_SURFACE_LOST_KHR);
        window.configure(KHAOZ_GPU_PRESENTATION_FIELD_EXTENT, initial.width + 1, initial.height);
        window.submit(window.record_clear(lost.framebuffer));
        REQUIRE(khaoz_gpu_device_frame_boundary(window.token, &notice) == KHAOZ_OK);
        CHECK(notice.reason == KHAOZ_GPU_REASON_NONE);
        CHECK(window.snapshot().generation == lost.generation);
        CHECK(window.snapshot().acquisitions == lost.acquisitions);
    }

    TEST_CASE("WindowFrameDeviceLossLatchesAndReleasesTheInstanceChild") {
        frame_driver driver;
        opened_window window(driver);
        const auto* first_call = "vkAcquireNextImageKHR";
        SUBCASE("acquire") { driver.next_acquire_result = VK_ERROR_DEVICE_LOST; }
        SUBCASE("present") {
            driver.next_present_result = VK_ERROR_DEVICE_LOST;
            first_call = "vkQueuePresentKHR";
        }
        const auto snapshot = window.snapshot();
        const auto list = window.record_clear(snapshot.framebuffer);
        window.submit(list);
        for (uint32_t frame = 0; frame < 3; ++frame) {
            khaoz_gpu_refusal loss{};
            REQUIRE(khaoz_gpu_device_frame_boundary(window.token, &loss) == KHAOZ_OK);
            CHECK(loss.reason == KHAOZ_GPU_REASON_DEVICE_LOST);
            REQUIRE(loss.driver_call != nullptr);
            CHECK(std::string_view{loss.driver_call} == first_call);
            window.configure(KHAOZ_GPU_PRESENTATION_FIELD_EXTENT, snapshot.width + frame, snapshot.height);
            REQUIRE(khaoz_gpu_commands_begin(window.token, list, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_commands_set_framebuffer(window.token, list, snapshot.framebuffer, nullptr, nullptr) ==
                    KHAOZ_OK);
            REQUIRE(khaoz_gpu_commands_end(window.token, list, nullptr) == KHAOZ_OK);
            window.submit(list);
        }
        const auto token = window.token;
        khaoz_gpu_device_info info{};
        REQUIRE(khaoz_gpu_device_describe(token, &info, nullptr) == KHAOZ_OK);
        CHECK(info.device_lost != 0);
        REQUIRE(khaoz_gpu_device_drain_for_close(token, UINT64_MAX, nullptr) == KHAOZ_OK);
        REQUIRE(window.close() == KHAOZ_OK);
        CHECK(driver.live_chains.empty());
        const auto lifecycle = driver.admission.recorded_lifecycle();
        CHECK(std::ranges::find(lifecycle, step::destroy_surface) != lifecycle.end());
        CHECK(lifecycle.back() == step::release);
        CHECK(khaoz_gpu_device_describe(token, &info, nullptr) == KHAOZ_ERROR_STALE_HANDLE);
    }

    TEST_CASE("WindowFrameNamesALossMetByAHostCompletionFence") {
        frame_driver driver;
        driver.admission.moltenvk_timestamps = true;
        opened_window window(driver);
        window.submit_timestamps();
        window.submit(window.record_clear(window.snapshot().framebuffer));
        driver.fail_next_fence_poll = driver.held_host_completion;
        driver.fence_poll_failure = VK_ERROR_DEVICE_LOST;
        khaoz_gpu_refusal loss{};
        REQUIRE(khaoz_gpu_device_frame_boundary(window.token, &loss) == KHAOZ_OK);
        CHECK(loss.reason == KHAOZ_GPU_REASON_DEVICE_LOST);
        REQUIRE(loss.driver_call != nullptr);
        CHECK(std::string_view{loss.driver_call} == "vkWaitForFences");
        REQUIRE(window.close() == KHAOZ_OK);
    }

    TEST_CASE("WindowFramePresentEnqueueFailureCanRetryTheSameSignal") {
        frame_driver driver;
        const opened_window window(driver);
        const auto initial = window.snapshot();
        window.submit(window.record_clear(initial.framebuffer));
        driver.next_present_result = VK_ERROR_OUT_OF_HOST_MEMORY;
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_device_frame_boundary(window.token, &refusal) == KHAOZ_ERROR_OUT_OF_MEMORY);
        CHECK(refusal.driver_result == VK_ERROR_OUT_OF_HOST_MEMORY);
        CHECK(window.snapshot().presents == initial.presents);
        window.present();
        CHECK(window.snapshot().presents > initial.presents);
    }

    TEST_CASE("WindowFrameCloseIsRefusedDuringFirstAcquireAndCanRetryWhileItsSignalIsHeld") {
        frame_driver driver;
        driver.hold_next_acquire = true;
        driver.on_acquire = [] {
            const auto token = registry_test_access::only_device(registry());
            khaoz_gpu_refusal refusal{};
            CHECK(khaoz_gpu_device_destroy(token, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_QUEUE_BUSY);
        };
        opened_window window(driver);
        const auto chain = driver.acquired_chain;
        khaoz_gpu_refusal refusal{};
        CHECK(window.close(&refusal) == KHAOZ_ERROR_FAULTED);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE);
        CHECK(refusal.subject == window.token);
        CHECK(refusal.actual_kind == KHAOZ_GPU_WINDOW_XLIB);
        CHECK(refusal.driver_result == VK_TIMEOUT);
        CHECK(driver.live_chains.contains(chain));
        CHECK_FALSE(driver.unsafe_release);
        CHECK(std::ranges::find(driver.admission.recorded_lifecycle(), step::release) ==
              driver.admission.recorded_lifecycle().end());
        driver.complete_acquire();
        REQUIRE(window.close() == KHAOZ_OK);
        CHECK_FALSE(driver.live_chains.contains(chain));
        CHECK_FALSE(driver.unsafe_release);
        CHECK(driver.admission.recorded_lifecycle().back() == step::release);
    }

    TEST_CASE("WindowFrameCloseRetainsTheWindowWhenPresentDrainIsInconclusive") {
        frame_driver driver;
        SUBCASE("matching fence still pending") {}
        SUBCASE("MoltenVK timestamped work can drain before the present") {
            driver.admission.moltenvk_timestamps = true;
        }
        SUBCASE("matching fence query failed") { driver.next_fence_wait = VK_ERROR_OUT_OF_HOST_MEMORY; }
        const auto expected = driver.next_fence_wait == VK_SUCCESS ? VK_TIMEOUT : driver.next_fence_wait;
        opened_window window(driver);
        const auto initial = window.snapshot();
        const auto chain = driver.acquired_chain;
        if (driver.admission.moltenvk_timestamps)
            window.submit_timestamps();
        window.submit(window.record_clear(initial.framebuffer));
        driver.hold_next_present = true;
        window.present();
        if (driver.admission.moltenvk_timestamps) {
            CHECK_FALSE(driver.unsafe_release);
            khaoz_gpu_refusal pending{};
            CHECK(khaoz_gpu_device_drain_for_close(window.token, 0, &pending) == KHAOZ_ERROR_FAULTED);
            CHECK(pending.reason == KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE);
            REQUIRE(pending.driver_call != nullptr);
            CHECK(std::string_view{pending.driver_call} == "vkWaitForFences");
            REQUIRE(driver.held_host_completion != VK_NULL_HANDLE);
            driver.complete_host_submission();
            CHECK(khaoz_gpu_device_drain_for_close(window.token, 0, nullptr) == KHAOZ_OK);
            uint32_t completed{};
            CHECK(khaoz_gpu_device_wait(window.token, UINT64_MAX, &completed, nullptr) == KHAOZ_OK);
            CHECK(completed == 1);
        }
        khaoz_gpu_refusal refusal{};
        CHECK(window.close(&refusal) == KHAOZ_ERROR_FAULTED);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE);
        CHECK(refusal.driver_result == expected);
        CHECK(driver.completed == driver.submitted);
        CHECK(driver.live_chains.contains(chain));
        CHECK_FALSE(driver.unsafe_release);
        CHECK(std::ranges::find(driver.admission.recorded_lifecycle(), step::release) ==
              driver.admission.recorded_lifecycle().end());
        driver.complete_present();
        REQUIRE(window.close() == KHAOZ_OK);
        CHECK_FALSE(driver.live_chains.contains(chain));
        CHECK_FALSE(driver.unsafe_release);
        CHECK(driver.admission.recorded_lifecycle().back() == step::release);
    }

    TEST_CASE("WindowFrameFailedAttachReleasesTheWindowAndPartialGeneration") {
        frame_driver driver;
        driver.next_view_result = VK_ERROR_OUT_OF_DEVICE_MEMORY;
        khaoz_gpu_refusal refusal{};
        CHECK(call(&refusal, [&] { static_cast<void>(opened_window(driver)); }) == KHAOZ_ERROR_OUT_OF_MEMORY);
        CHECK(refusal.driver_result == VK_ERROR_OUT_OF_DEVICE_MEMORY);
        CHECK(driver.live_chains.empty());
        const auto lifecycle = driver.admission.recorded_lifecycle();
        CHECK(std::ranges::find(lifecycle, step::destroy_surface) != lifecycle.end());
        CHECK(lifecycle.back() == step::release);
    }

    TEST_CASE("WindowFramePreservesAnUnusedAcquire") {
        frame_driver driver;
        {
            const opened_window window(driver);
            const auto first = window.snapshot();
            window.present();
            window.present();
            const auto held = window.snapshot();
            CHECK(held.acquisitions == 1);
            CHECK(held.sequence == first.sequence);
            CHECK(held.presents == 0);
            CHECK(driver.acquired == std::vector<uint32_t>{0});
            CHECK(driver.acquire_waits == 0);
            khaoz_gpu_device_counters counters{};
            counters.size = sizeof(counters);
            counters.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
            REQUIRE(khaoz_gpu_device_read_counters(window.token, &counters, nullptr) == KHAOZ_OK);
            CHECK(counters.frames_begun == 2);
        }
        CHECK(driver.acquire_signal == VK_NULL_HANDLE);
        CHECK(driver.destroyed_chains == 1);
        std::ranges::sort(driver.destroyed_views, std::less<>{});
        CHECK(driver.destroyed_views == std::vector{frame_driver::view(0), frame_driver::view(1)});
    }

    TEST_CASE("WindowFrameOffscreenWorkDoesNotConsumeTheAcquire") {
        frame_driver driver;
        const opened_window window(driver);
        const auto first = window.snapshot();
        const auto offscreen = window.commands();
        REQUIRE(khaoz_gpu_commands_end(window.token, offscreen, nullptr) == KHAOZ_OK);
        window.submit(offscreen);
        window.present();
        CHECK(window.snapshot().sequence == first.sequence);
        CHECK(driver.acquire_waits == 0);
        window.submit(window.record_clear(first.framebuffer));
        window.present();
        CHECK(driver.acquire_waits == 1);
        CHECK(driver.written == std::vector{frame_driver::view(0)});
        CHECK(driver.presented == std::vector<uint32_t>{0});
    }

    TEST_CASE("WindowFramePresentsAfterTheLastImageWriterOnEitherQueue") {
        frame_driver driver;
        SUBCASE("combined") { driver.admission.split = false; }
        SUBCASE("split") {}
        const opened_window window(driver, false);
        const auto initial = window.snapshot();
        const auto first = window.record_clear(initial.framebuffer);
        const auto last = window.record_clear(initial.framebuffer);
        window.submit(first);
        window.submit(last);
        CHECK(driver.presented.empty());
        window.present();
        CHECK(driver.acquire_waits == 1);
        CHECK(driver.written == std::vector{frame_driver::view(0), frame_driver::view(0)});
        CHECK(driver.present_wait == 2);
        CHECK(driver.presented == std::vector<uint32_t>{0});
        CHECK(driver.submitted_queue == window_token<VkQueue>(20));
        CHECK(driver.presented_queue == window_token<VkQueue>(driver.admission.split ? 21u : 20u));
        CHECK(driver.swapchain.sharing ==
              (driver.admission.split ? VK_SHARING_MODE_CONCURRENT : VK_SHARING_MODE_EXCLUSIVE));
        CHECK(driver.sharing_families ==
              (driver.admission.split ? std::vector<uint32_t>{0, 1} : std::vector<uint32_t>{}));
        const auto next = window.snapshot();
        CHECK(next.framebuffer == initial.framebuffer);
        CHECK(next.generation == initial.generation);
        CHECK(next.sequence > initial.sequence);
        CHECK(next.acquisitions == 2);
        CHECK(next.image_submissions == 2);
        CHECK(next.presents == 1);
        window.submit(window.record_clear(next.framebuffer));
        window.present();
        CHECK(driver.presented == std::vector<uint32_t>{0, 1});
        CHECK(driver.written.back() == frame_driver::view(1));
        window.submit(window.record_clear(window.snapshot().framebuffer));
        window.present();
        CHECK(driver.presented == std::vector<uint32_t>{0, 1, 0});
        CHECK(driver.written.back() == frame_driver::view(0));
    }

    TEST_CASE("WindowFrameWaitsBeforeReusingAnAcquireSemaphore") {
        frame_driver driver;
        driver.complete_on_submit = false;
        const opened_window window(driver);
        static constexpr uint64_t frames_to_wrap = frame_driver::image_count + 1;
        driver.on_timeline_wait = [](uint64_t through) {
            auto& state = *frame_driver::active;
            CHECK(through == 1);
            CHECK(state.completed == 0);
            CHECK(state.submitted > through);
            state.completed = through;
        };

        for (uint64_t frame = 0; frame < frames_to_wrap; ++frame) {
            window.submit(window.record_clear(window.snapshot().framebuffer));
            window.present();
        }
        const auto wrapped = window.snapshot();
        CHECK(wrapped.acquisitions == frames_to_wrap + 1);
        CHECK(wrapped.presents == frames_to_wrap);
        CHECK((wrapped.flags & KHAOZ_GPU_PRESENTATION_DRAWABLE) != 0);
        CHECK(driver.completed == 1);
    }

    TEST_CASE("WindowFrameRejectsARecordedImageAfterItWasPresented") {
        frame_driver driver;
        const opened_window window(driver);
        const auto initial = window.snapshot();
        const auto stale = window.record_clear(initial.framebuffer);
        window.submit(window.record_clear(initial.framebuffer));
        window.present();
        const auto current = window.snapshot();
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_submit(window.token, stale, nullptr, 0, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_FRAME_STALE);
        CHECK(refusal.subject == stale);
        CHECK(refusal.dynamic_offset.ring_base == initial.sequence);
        CHECK(refusal.limit == current.sequence);
        CHECK(driver.written == std::vector{frame_driver::view(0)});
        window.submit(window.record_clear(current.framebuffer));
        window.present();
        CHECK(driver.presented == std::vector<uint32_t>{0, 1});
    }

    TEST_CASE("WindowFrameCannotBindUntilItHasAnAcquiredImage") {
        frame_driver driver;
        auto format = abi_u32(KHAOZ_GPU_FORMAT_BGRA8_UNORM);
        SUBCASE("BGRA surface") {}
        SUBCASE("RGBA surface") {
            driver.admission.window_format = VK_FORMAT_R8G8B8A8_UNORM;
            format = abi_u32(KHAOZ_GPU_FORMAT_RGBA8_UNORM);
        }
        driver.acquire_timeout = true;
        const opened_window window(driver);
        const auto initial = window.snapshot();
        REQUIRE(initial.framebuffer != 0);
        CHECK((initial.flags & KHAOZ_GPU_PRESENTATION_DRAWABLE) == 0);
        CHECK(initial.acquisitions == 0);
        CHECK(initial.format == format);
        check_window_framebuffer(window.token, initial);
        CHECK(window.snapshot().acquisitions == 0);
        const auto list = window.commands();
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_commands_set_framebuffer(window.token, list, initial.framebuffer, nullptr, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_FRAME_UNAVAILABLE);
        CHECK(refusal.subject == initial.framebuffer);
        CHECK(driver.acquire_timeouts.front() == 0);
        REQUIRE(driver.acquire_timeouts.size() == 2);
        CHECK(driver.acquire_timeouts.back() != 0);
        CHECK(driver.acquire_timeouts.back() != UINT64_MAX);
        khaoz_gpu_device_counters counters{};
        counters.size = sizeof(counters);
        counters.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        REQUIRE(khaoz_gpu_device_read_counters(window.token, &counters, nullptr) == KHAOZ_OK);
        CHECK(counters.acquire_wait_count == 1);

        driver.acquire_timeout = false;
        window.present();
        const auto acquired = window.snapshot();
        REQUIRE((acquired.flags & KHAOZ_GPU_PRESENTATION_DRAWABLE) != 0);
        CHECK(acquired.framebuffer == initial.framebuffer);
        CHECK(acquired.format == format);
        check_window_framebuffer(window.token, acquired);
        CHECK(khaoz_gpu_commands_set_framebuffer(window.token, list, initial.framebuffer, nullptr, nullptr) ==
              KHAOZ_OK);
    }

    TEST_CASE("WindowFrameSnapshotUsesSurfaceExtentAndKeepsItsBorrowedToken") {
        frame_driver driver;
        const opened_window window(driver);
        const auto initial = window.snapshot();
        REQUIRE(initial.framebuffer != 0);
        CHECK(initial.width == 640);
        CHECK(initial.height == 480);
        CHECK(initial.format == KHAOZ_GPU_FORMAT_BGRA8_UNORM);
        CHECK(initial.flags == (abi_u32(KHAOZ_GPU_PRESENTATION_VSYNC) | abi_u32(KHAOZ_GPU_PRESENTATION_DRAWABLE) |
                                abi_u32(KHAOZ_GPU_PRESENTATION_CAPTURE_SUPPORTED)));
        CHECK(driver.swapchain.alpha == VK_COMPOSITE_ALPHA_PRE_MULTIPLIED_BIT_KHR);
        CHECK(driver.swapchain.image_count == 2);
        CHECK(driver.swapchain.usage ==
              (abi_u32(VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT) | abi_u32(VK_IMAGE_USAGE_TRANSFER_DST_BIT)));
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_resource_destroy(window.token, initial.framebuffer, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_FRAMEBUFFER_OWNED);
        CHECK(refusal.subject == initial.framebuffer);
        window.submit(window.record_clear(initial.framebuffer));
        window.present();
        CHECK(window.snapshot().framebuffer == initial.framebuffer);
    }

    TEST_CASE("WindowPresentationSnapshotRejectsAnInvalidHeader") {
        frame_driver driver;
        const opened_window window(driver);
        const auto initial = window.snapshot();
        struct guarded_snapshot {
            khaoz_gpu_presentation_snapshot_v2 output;
            uint64_t end;
        };
        constexpr uint64_t canary = 0x123456789abcdef0;
        guarded_snapshot buffer{};
        buffer.end = canary;
        auto& output = buffer.output;
        output.legacy.size = sizeof(output);
        output.legacy.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        output.present_attempts = canary;
        bool extended = true;
        bool valid = true;
        SUBCASE("legacy callers only supply the prefix") {
            output.legacy.size = sizeof(output.legacy);
            extended = false;
        }
        SUBCASE("extended callers supply the entire record") {}
        SUBCASE("unknown legacy size") {
            output.legacy.size = sizeof(output.legacy) - 1;
            valid = false;
        }
        SUBCASE("unknown extended size") {
            --output.legacy.size;
            valid = false;
        }
        SUBCASE("unknown legacy version") {
            output.legacy.size = sizeof(output.legacy);
            ++output.legacy.version;
            valid = false;
        }
        SUBCASE("unknown extended version") {
            ++output.legacy.version;
            valid = false;
        }
        unsigned char before[sizeof(buffer)];
        std::memcpy(before, &buffer, sizeof(buffer));
        khaoz_gpu_refusal refusal{};
        const auto status = khaoz_gpu_device_read_presentation(window.token, &output.legacy, &refusal);
        if (valid) {
            REQUIRE(status == KHAOZ_OK);
            CHECK(output.legacy.framebuffer == initial.framebuffer);
            CHECK(buffer.end == canary);
            if (extended) {
                CHECK(output.present_attempts == 0);
                CHECK(output.present_mode == VK_PRESENT_MODE_FIFO_KHR);
                CHECK(output.supported_mode_count == 1);
                CHECK(output.supported_modes[0] == VK_PRESENT_MODE_FIFO_KHR);
                CHECK(output.instance_api_version == VK_API_VERSION_1_3);
                CHECK((output.instance_features & KHAOZ_GPU_WINDOW_INSTANCE_SURFACE) != 0);
                CHECK((output.device_features & KHAOZ_GPU_WINDOW_DEVICE_SWAPCHAIN) != 0);
            } else {
                const auto suffix = std::as_bytes(std::span{&buffer, 1}).subspan(sizeof(output.legacy));
                CHECK(std::memcmp(suffix.data(), before + sizeof(output.legacy), suffix.size()) == 0);
            }
        } else {
            CHECK(status == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.reason == KHAOZ_GPU_REASON_DESCRIPTOR);
            CHECK(std::memcmp(&buffer, before, sizeof(buffer)) == 0);
        }
    }

    TEST_CASE("WindowFrameRejectedWriterLeavesAcquireAvailableForRetry") {
        frame_driver driver;
        const opened_window window(driver);
        bool retry_writer = true;
        SUBCASE("a refused first writer can retry") {}
        SUBCASE("a refused later writer leaves the earlier writer eligible for present") {
            window.submit(window.record_clear(window.snapshot().framebuffer));
            retry_writer = false;
        }
        const auto list = window.record_clear(window.snapshot().framebuffer);
        driver.fail_writer = true;
        CHECK(khaoz_gpu_submit(window.token, list, nullptr, 0, nullptr) == KHAOZ_ERROR_OUT_OF_MEMORY);
        CHECK(window.snapshot().image_submissions == (retry_writer ? 0 : 1));
        if (retry_writer) {
            driver.fail_writer = false;
            window.submit(list);
        }
        window.present();
        CHECK(driver.acquire_waits == 1);
        CHECK(driver.presented == std::vector<uint32_t>{0});
    }

    TEST_CASE("WindowFrameHostReentryCanReadStateWhileQueueAdmissionIsReserved") {
        frame_driver driver;
        driver.admission.split = false;
        const opened_window window(driver);
        const auto list = window.commands();
        REQUIRE(khaoz_gpu_commands_end(window.token, list, nullptr) == KHAOZ_OK);
        window.submit(window.record_clear(window.snapshot().framebuffer));
        static thread_local const opened_window* callback_window{};
        static thread_local khaoz_gpu_handle callback_list{};
        callback_window = &window;
        callback_list = list;
        driver.on_present = [] {
            const auto presenting = callback_window->snapshot();
            CHECK(presenting.presents == 0);
            CHECK((presenting.flags & KHAOZ_GPU_PRESENTATION_DRAWABLE) == 0);
            khaoz_gpu_refusal refusal{};
            CHECK(khaoz_gpu_submit(callback_window->token, callback_list, nullptr, 0, &refusal) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_QUEUE_BUSY);
            uint32_t complete = 1;
            CHECK(khaoz_gpu_device_wait(callback_window->token, 0, &complete, nullptr) == KHAOZ_OK);
            CHECK(complete == 0);
            CHECK(khaoz_gpu_device_drain_for_close(callback_window->token, 0, &refusal) == KHAOZ_ERROR_FAULTED);
            CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE);
            CHECK(refusal.subject == callback_window->token);
            CHECK(refusal.actual_kind == KHAOZ_GPU_WINDOW_XLIB);
            CHECK(khaoz_gpu_device_destroy(callback_window->token, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_QUEUE_BUSY);
        };
        driver.on_acquire = [] { CHECK(callback_window->snapshot().presents == 1); };
        window.present();
        CHECK(window.snapshot().presents == 1);
        window.submit(list);
        callback_window = nullptr;
    }
}
