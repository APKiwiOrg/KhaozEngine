#include "gpu_window_frame_driver.hpp"

#include "gpu/presentation/windowed_api.hpp"

#include <doctest/doctest.h>

namespace {

using namespace khaoz::gpu;
using namespace khaoz::gpu::test;
using namespace khaoz::vulkan;

class opened_window {
  public:
    explicit opened_window(frame_driver& driver, bool vsync = true)
        : token(open_windowed_gpu_device(driver.admission.request(), {.frames_in_flight = 3, .window_vsync = vsync},
                                         window_driver::lease(), window_driver::loader)) {
        REQUIRE(token != 0);
    }

    ~opened_window() {
        if (token != 0)
            CHECK(khaoz_gpu_device_destroy(token, nullptr) == KHAOZ_OK);
    }
    opened_window(const opened_window&) = delete;
    opened_window& operator=(const opened_window&) = delete;

    khaoz_gpu_presentation_snapshot snapshot() const {
        khaoz_gpu_presentation_snapshot snapshot{};
        snapshot.size = sizeof(snapshot);
        snapshot.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        REQUIRE(khaoz_gpu_device_read_presentation(token, &snapshot, nullptr) == KHAOZ_OK);
        return snapshot;
    }

    khaoz_gpu_handle commands() const {
        khaoz_gpu_handle list{};
        REQUIRE(khaoz_gpu_commands_create(token, &list, nullptr) == KHAOZ_OK);
        REQUIRE(khaoz_gpu_commands_begin(token, list, nullptr) == KHAOZ_OK);
        return list;
    }

    khaoz_gpu_handle record_clear(khaoz_gpu_handle target) const {
        const auto list = commands();
        REQUIRE(khaoz_gpu_commands_set_framebuffer(token, list, target, nullptr, nullptr) == KHAOZ_OK);
        const khaoz_gpu_color_clear_desc clear{
            sizeof(khaoz_gpu_color_clear_desc), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0.5f, 0.25f, 1.0f, 1.0f};
        REQUIRE(khaoz_gpu_commands_clear_color(token, list, &clear, nullptr) == KHAOZ_OK);
        REQUIRE(khaoz_gpu_commands_end(token, list, nullptr) == KHAOZ_OK);
        return list;
    }

    void submit(khaoz_gpu_handle list) const {
        REQUIRE(khaoz_gpu_submit(token, list, nullptr, 0, nullptr) == KHAOZ_OK);
    }
    void present() const { REQUIRE(khaoz_gpu_device_frame_boundary(token, nullptr) == KHAOZ_OK); }

    khaoz_gpu_handle token;
};

} // namespace

TEST_SUITE("GpuVulkanWindowFrames") {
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
            CHECK(state.submitted == frames_to_wrap);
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
        driver.acquire_timeout = true;
        const opened_window window(driver);
        const auto initial = window.snapshot();
        REQUIRE(initial.framebuffer != 0);
        CHECK((initial.flags & KHAOZ_GPU_PRESENTATION_DRAWABLE) == 0);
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
        CHECK((window.snapshot().flags & KHAOZ_GPU_PRESENTATION_DRAWABLE) != 0);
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
        auto snapshot = window.snapshot();
        SUBCASE("size") { --snapshot.size; }
        SUBCASE("version") { ++snapshot.version; }
        constexpr uint64_t unchanged = 42;
        snapshot.presents = unchanged;
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_device_read_presentation(window.token, &snapshot, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_DESCRIPTOR);
        CHECK(snapshot.presents == unchanged);
        CHECK(window.snapshot().presents == 0);
    }

    TEST_CASE("WindowFrameRejectedWriterLeavesAcquireAvailableForRetry") {
        frame_driver driver;
        const opened_window window(driver);
        const auto list = window.record_clear(window.snapshot().framebuffer);
        driver.fail_writer = true;
        CHECK(khaoz_gpu_submit(window.token, list, nullptr, 0, nullptr) == KHAOZ_ERROR_OUT_OF_MEMORY);
        CHECK(window.snapshot().image_submissions == 0);
        driver.fail_writer = false;
        window.submit(list);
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
