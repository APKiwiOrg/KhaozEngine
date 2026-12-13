#include <doctest/doctest.h>

#include "gpu/presentation/windowed_api.hpp"
#include "gpu_opened_window.hpp"
#include "gpu_registry_test_access.hpp"

#include <algorithm>
#include <cstdlib>
#include <new>
#include <string_view>

namespace {
thread_local bool reject_registry_allocation{};
thread_local bool reject_host_allocation{};
thread_local bool host_allocation_refused{};

struct startup_tokens {
    khaoz_gpu_handle device{};
    khaoz_gpu_handle framebuffer{};
};

thread_local startup_tokens startup;

khaoz_status with_registry_allocation_refused(auto call) {
    reject_registry_allocation = true;
    const auto status = call();
    reject_registry_allocation = false;
    return status;
}

// A named creator, because MSVC 14.52 crashes (C1001) converting the equivalent lambda to the creator pointer.
khaoz_gpu_handle open_test_window(const khaoz_gpu_device_windowed_desc& request,
                                  khaoz::gpu::device_open_options options, std::unique_ptr<khaoz::gpu::window_lease>) {
    using khaoz::gpu::test::window_driver;
    return khaoz::vulkan::open_windowed_gpu_device(request.startup.legacy, options, window_driver::lease(),
                                                   window_driver::loader);
}

} // namespace

void* operator new(std::size_t size) {
    if (reject_host_allocation) {
        host_allocation_refused = true;
        throw std::bad_alloc{};
    }
    if (reject_registry_allocation && size == sizeof(khaoz::gpu::handles))
        throw std::bad_alloc{};
    // NOLINTNEXTLINE(cppcoreguidelines-avoid-malloc): This executable replaces scalar allocation for the cold ABI test.
    if (auto* memory = std::malloc(size == 0 ? 1 : size))
        return memory;
    throw std::bad_alloc{};
}

void operator delete(void* memory) noexcept {
    // NOLINTNEXTLINE(cppcoreguidelines-avoid-malloc): Match the test executable's scalar allocation.
    std::free(memory);
}

void operator delete(void* memory, std::size_t) noexcept { ::operator delete(memory); }

TEST_CASE("ColdLegacyCallsPreserveAdmissionBeforeRegistryAllocation") {
    khaoz_gpu_refusal refusal{};
    const auto describe =
        with_registry_allocation_refused([&] { return khaoz_gpu_device_describe_v2(0, nullptr, &refusal); });
    CHECK(describe == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(refusal.reason == khaoz::gpu::abi_u32(KHAOZ_GPU_REASON_DESCRIPTOR));

    const auto counters =
        with_registry_allocation_refused([&] { return khaoz_gpu_device_read_counters(0, nullptr, &refusal); });
    CHECK(counters == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(refusal.reason == khaoz::gpu::abi_u32(KHAOZ_GPU_REASON_DESCRIPTOR));

    uint32_t signaled{1};
    const auto poll =
        with_registry_allocation_refused([&] { return khaoz_gpu_fence_signaled(0, 0, &signaled, &refusal); });
    CHECK(poll == KHAOZ_ERROR_OUT_OF_MEMORY);
    CHECK(refusal.reason == 0);
    CHECK(signaled == 0);
}

TEST_CASE("WindowStartupRevokesBothTokensUnderHostAllocationFailure") {
    using namespace khaoz::gpu;
    using namespace khaoz::gpu::test;
    using namespace khaoz::vulkan;

    frame_driver driver;
    driver.on_acquire = [] {
        startup.device = registry_test_access::only_device(registry());
        khaoz_gpu_presentation_snapshot snapshot{};
        snapshot.size = sizeof(snapshot);
        snapshot.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        REQUIRE(khaoz_gpu_device_read_presentation(startup.device, &snapshot, nullptr) == KHAOZ_OK);
        startup.framebuffer = snapshot.framebuffer;
        REQUIRE(startup.framebuffer != 0);
        reject_host_allocation = true;
    };

    khaoz_gpu_device_windowed_desc request{};
    request.size = sizeof(request);
    request.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    request.width = 320;
    request.height = 240;
    request.flags = KHAOZ_GPU_WINDOW_DRAWABLE_AVAILABLE;
    request.window = {sizeof(request.window), KHAOZ_GPU_DESCRIPTOR_VERSION, KHAOZ_GPU_WINDOW_XLIB, 0, 1, 2};
    request.startup.size = sizeof(request.startup);
    request.startup.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    request.startup.legacy = driver.admission.request();
    request.startup.legacy.size = sizeof(request.startup.legacy);
    request.startup.legacy.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    khaoz_gpu_handle published = 1;
    khaoz_gpu_refusal refusal{};
    const auto status = create_windowed_device(&request, &published, &refusal, open_test_window);
    reject_host_allocation = false;

    CHECK(host_allocation_refused);
    CHECK(status == KHAOZ_ERROR_OUT_OF_MEMORY);
    CHECK(published == 0);
    khaoz_gpu_device_info description{};
    const auto device_status = khaoz_gpu_device_describe(startup.device, &description, &refusal);
    CHECK(device_status == KHAOZ_ERROR_STALE_HANDLE);
    const auto framebuffer_status = call(&refusal, [&] {
        static_cast<void>(registry().inspect(startup.device, startup.framebuffer, KHAOZ_GPU_KIND_FRAMEBUFFER));
    });
    CHECK(framebuffer_status == KHAOZ_ERROR_STALE_HANDLE);
    const auto lifecycle = driver.admission.recorded_lifecycle();
    CHECK(std::ranges::count(lifecycle, step::destroy_surface) == 1);
    CHECK(std::ranges::count(lifecycle, step::release) == 1);
    CHECK(driver.destroyed_chains == 1);
    if (device_status == KHAOZ_OK)
        CHECK(khaoz_gpu_device_destroy(startup.device, nullptr) == KHAOZ_OK);
}

TEST_CASE("WindowCloseRetainsTheLeaseWhileCheckingTimestampFencesUnderAllocationFailure") {
    using namespace khaoz::gpu::test;

    frame_driver driver;
    driver.admission.moltenvk_timestamps = true;
    opened_window window(driver);
    driver.complete_on_submit = false;
    window.submit_timestamps();
    REQUIRE(driver.held_host_completion != VK_NULL_HANDLE);
    SUBCASE("allocations allowed") {
        driver.on_timeline_wait = [](uint64_t through) { frame_driver::active->completed = through; };
    }
    SUBCASE("allocations refused during the fence walk") {
        driver.on_timeline_wait = [](uint64_t through) {
            frame_driver::active->completed = through;
            reject_host_allocation = true;
        };
    }

    host_allocation_refused = false;
    const auto token = window.token;
    khaoz_gpu_refusal refusal{};
    const auto status = window.close(&refusal);
    reject_host_allocation = false;

    CHECK(status == KHAOZ_ERROR_FAULTED);
    CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE);
    CHECK(refusal.subject == token);
    CHECK(refusal.actual_kind == KHAOZ_GPU_WINDOW_XLIB);
    CHECK(refusal.driver_result == VK_TIMEOUT);
    CHECK(std::string_view{refusal.driver_call != nullptr ? refusal.driver_call : ""} == "vkWaitForFences");
    CHECK_FALSE(host_allocation_refused);
    const auto lifecycle = driver.admission.recorded_lifecycle();
    CHECK(std::ranges::find(lifecycle, step::release) == lifecycle.end());
    CHECK_FALSE(driver.unsafe_release);

    if (status != KHAOZ_OK) {
        driver.complete_host_submission();
        REQUIRE(window.close() == KHAOZ_OK);
        CHECK(driver.admission.recorded_lifecycle().back() == step::release);
        CHECK_FALSE(driver.unsafe_release);
    }
}
