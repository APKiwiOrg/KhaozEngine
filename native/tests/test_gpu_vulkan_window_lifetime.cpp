#include "gpu_window_frame_driver.hpp"

#include "gpu/presentation/windowed_api.hpp"

#include <doctest/doctest.h>

using namespace khaoz::gpu;
using namespace khaoz::gpu::test;
using namespace khaoz::vulkan;

TEST_SUITE("GpuVulkanWindowLifetime") {

    TEST_CASE("VulkanSeparatesAdapterIdentityFromDeviceSoftwareDiagnostics") {
        frame_driver frames;
        auto& driver = frames.admission;
        driver.first_presents = true;
        bool llvmpipe = false;
        bool software = false;
        SUBCASE("discrete hardware") {}
        SUBCASE("integrated hardware") { driver.first_device_type = VK_PHYSICAL_DEVICE_TYPE_INTEGRATED_GPU; }
        SUBCASE("CPU device without llvmpipe") {
            driver.first_device_type = VK_PHYSICAL_DEVICE_TYPE_CPU;
            driver.first_driver_id = VK_DRIVER_ID_GOOGLE_SWIFTSHADER;
            software = true;
        }
        SUBCASE("Mesa llvmpipe driver without CPU device type") {
            driver.first_driver_id = VK_DRIVER_ID_MESA_LLVMPIPE;
            llvmpipe = true;
            software = true;
        }

        auto request = driver.request();
        request.selection_context = &llvmpipe;
        request.select_adapter = [](const khaoz_gpu_adapter* adapters, uint32_t size, void* context) -> int32_t {
            REQUIRE(size == 2);
            CHECK((adapters[0].software_adapter != 0) == *static_cast<const bool*>(context));
            CHECK(adapters[0].api_version == VK_API_VERSION_1_3);
            return 0;
        };
        const auto token =
            open_windowed_gpu_device(request, {.frames_in_flight = 3}, driver.lease(), window_driver::loader);
        REQUIRE(token != 0);
        khaoz_gpu_device_info description{};
        CHECK(khaoz_gpu_device_describe(token, &description, nullptr) == KHAOZ_OK);
        CHECK((description.software_adapter != 0) == software);
        CHECK(khaoz_gpu_device_destroy(token, nullptr) == KHAOZ_OK);
    }

    TEST_CASE("WindowSelectionRanksOnlyAdmittedAdapters") {
        window_driver driver;
        SUBCASE("both eligible") { driver.first_presents = true; }
        SUBCASE("only the second presents") {}
        device opened{3};
        opened.open(driver.request(), driver.lease(), window_driver::loader);
        CHECK(opened.physical.handle == (driver.first_presents ? driver.first() : driver.second()));
        CHECK(driver.swapchain_enabled);
        CHECK(driver.queue_families == std::vector<uint32_t>{0, 1});
        CHECK(opened.present_queue() == window_token<VkQueue>(21));
        CHECK(opened.physical.timestamp_valid_bits == 48);
    }

    TEST_CASE("WindowLogicalDeviceUsesOneQueueForCombinedFamilies") {
        window_driver driver;
        driver.split = false;
        device opened{3};
        opened.open(driver.request(), driver.lease(), window_driver::loader);
        CHECK(driver.queue_families == std::vector<uint32_t>{0});
        CHECK(opened.present_queue() == window_token<VkQueue>(20));
    }

    TEST_CASE("WindowAdmissionReportsMixedAdapterRejections") {
        window_driver driver;
        driver.first_has_swapchain = false;
        auto request = driver.request();
        {
            device control{3};
            control.open(request, driver.lease(), window_driver::loader);
            REQUIRE(control.physical.handle == driver.second());
        }
        driver.lifecycle_size = 0;
        driver.second_presents = false;

        request.select_adapter = [](const khaoz_gpu_adapter* adapters, uint32_t size, void*) -> int32_t {
            REQUIRE(size == 2);
            CHECK(adapters[0].window_reason == KHAOZ_GPU_REASON_WINDOW_SWAPCHAIN_EXTENSION);
            CHECK(adapters[1].window_reason == KHAOZ_GPU_REASON_WINDOW_PRESENT_QUEUE);
            return -1;
        };
        khaoz_gpu_refusal refusal{};
        CHECK(call(&refusal, [&] {
                  device rejected{3};
                  rejected.open(request, driver.lease(), window_driver::loader);
              }) == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_ADAPTERS_REJECTED);
        CHECK(refusal.actual_kind == KHAOZ_GPU_WINDOW_XLIB);
        CHECK(refusal.invalid_value ==
              (abi_u32(KHAOZ_GPU_WINDOW_ADAPTER_SWAPCHAIN) | abi_u32(KHAOZ_GPU_WINDOW_ADAPTER_PRESENT_QUEUE)));
    }

    TEST_CASE("WindowOpenTellsAMissingDriverFromAMissingWindowExtension") {
        window_driver driver;
        driver.surface_extensions = false;
        khaoz_gpu_reason reason{KHAOZ_GPU_REASON_NO_DEVICES};
        std::string_view call_name;
        std::vector expected{step::acquire, step::instance, step::destroy_instance, step::release};
        SUBCASE("no driver behind the loader") {
            driver.instance_result = VK_ERROR_INCOMPATIBLE_DRIVER;
            reason = KHAOZ_GPU_REASON_NO_DRIVER;
            call_name = "vkCreateInstance";
            expected = {step::acquire, step::release};
        }
        SUBCASE("a driver without window support") { reason = KHAOZ_GPU_REASON_WINDOW_INSTANCE_EXTENSION; }
        SUBCASE("a driver without a surface query") {
            driver.surface_extensions = true;
            driver.surface_formats = false;
            reason = KHAOZ_GPU_REASON_WINDOW_SURFACE_UNAVAILABLE;
            call_name = "vkGetPhysicalDeviceSurfaceFormatsKHR";
        }
        SUBCASE("a driver without a device, and the loader fails the count") {
            driver.adapter_count = 0;
            driver.count_result = VK_ERROR_INITIALIZATION_FAILED;
        }
        SUBCASE("a driver without a device, and the loader counts zero") { driver.adapter_count = 0; }
        khaoz_gpu_refusal refusal{};
        CHECK(call(&refusal, [&] {
                  device refused{3};
                  refused.open(driver.request(), driver.lease(), window_driver::loader);
              }) == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(refusal.reason == reason);
        CHECK(refusal.driver_result == driver.instance_result);
        CHECK((refusal.driver_call == nullptr ? std::string_view{} : refusal.driver_call) == call_name);
        const auto actual = driver.recorded_lifecycle();
        CHECK(std::vector(actual.begin(), actual.end()) == expected);
    }

    TEST_CASE("DeviceSelectionTellsNoDeviceFromAFailedDeviceList") {
        window_driver driver;
        khaoz_gpu_reason reason{KHAOZ_GPU_REASON_NO_DEVICES};
        SUBCASE("the loader fails the count") {
            driver.adapter_count = 0;
            driver.count_result = VK_ERROR_INITIALIZATION_FAILED;
        }
        SUBCASE("the loader counts zero") { driver.adapter_count = 0; }
        SUBCASE("the list fails after a count") {
            driver.list_result = VK_ERROR_INITIALIZATION_FAILED;
            reason = KHAOZ_GPU_REASON_DRIVER;
        }
        khaoz_gpu_refusal refusal{};
        CHECK(call(&refusal, [&] {
                  device refused{3};
                  refused.open(driver.request(), driver.lease(), window_driver::loader);
              }) != KHAOZ_OK);
        CHECK(refusal.reason == reason);
        CHECK(refusal.driver_result == driver.list_result);
    }

    TEST_CASE("WindowSelectorDeclineIgnoresAnOtherwiseRejectedName") {
        window_driver driver;
        driver.first_has_swapchain = false;
        auto request = driver.request();
        request.adapter_name = "Discrete";
        {
            device control{3};
            control.open(request, driver.lease(), window_driver::loader);
            REQUIRE(control.physical.handle == driver.second());
        }
        driver.lifecycle_size = 0;
        request.select_adapter = [](const khaoz_gpu_adapter*, uint32_t, void*) -> int32_t { return -1; };
        khaoz_gpu_refusal refusal{};
        CHECK(call(&refusal, [&] {
                  device declined{3};
                  declined.open(request, driver.lease(), window_driver::loader);
              }) == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_SELECTION_DECLINED);
        CHECK(refusal.actual_kind == KHAOZ_GPU_WINDOW_XLIB);
    }

    TEST_CASE("WindowDeviceDestroyRequiresTheOwnerThread") {
        frame_driver frames;
        auto& driver = frames.admission;
        const auto token =
            open_windowed_gpu_device(driver.request(), {.frames_in_flight = 3}, driver.lease(), window_driver::loader);
        REQUIRE(token != 0);
        khaoz_gpu_refusal refusal{};
        khaoz_status result{};
        std::thread other{[&] { result = khaoz_gpu_device_destroy(token, &refusal); }};
        other.join();
        CHECK(result == KHAOZ_ERROR_WRONG_OWNER);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_THREAD);
        CHECK(refusal.actual_kind == KHAOZ_GPU_WINDOW_XLIB);

        khaoz_gpu_device_info description{};
        CHECK(khaoz_gpu_device_describe(token, &description, &refusal) == KHAOZ_OK);
        const auto live = driver.recorded_lifecycle();
        CHECK(std::ranges::find(live, step::destroy_surface) == live.end());
        CHECK(std::ranges::find(live, step::release) == live.end());

        REQUIRE(khaoz_gpu_device_destroy(token, &refusal) == KHAOZ_OK);
        const auto retired = driver.recorded_lifecycle();
        CHECK(std::ranges::find(retired, step::destroy_surface) != retired.end());
        REQUIRE_FALSE(retired.empty());
        CHECK(retired.back() == step::release);
        CHECK(khaoz_gpu_device_describe(token, &description, &refusal) == KHAOZ_ERROR_STALE_HANDLE);
    }

    TEST_CASE("WindowOpenUnwindsTheDeviceSurfaceInstanceAndLease") {
        window_driver driver;
        SUBCASE("success") {}
        SUBCASE("completion timeline unavailable") { driver.fail_timeline = true; }
        SUBCASE("swapchain extension unavailable") { driver.has_swapchain = false; }
        khaoz_gpu_refusal refusal{};
        const auto status = call(&refusal, [&] {
            device opened{3};
            opened.open(driver.request(), driver.lease(), window_driver::loader);
        });
        auto expected = std::vector{step::acquire, step::instance, step::surface};
        if (driver.has_swapchain) {
            expected.push_back(step::device);
            if (!driver.fail_timeline) {
                expected.push_back(step::timeline);
                expected.push_back(step::destroy_timeline);
            }
            expected.push_back(step::destroy_device);
        }
        expected.insert(expected.end(), {step::destroy_surface, step::destroy_instance, step::release});
        const auto actual = driver.recorded_lifecycle();
        CHECK(std::vector(actual.begin(), actual.end()) == expected);
        if (!driver.has_swapchain) {
            CHECK(status == KHAOZ_ERROR_UNSUPPORTED);
            CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_SWAPCHAIN_EXTENSION);
            CHECK(refusal.actual_kind == KHAOZ_GPU_WINDOW_XLIB);
        } else if (driver.fail_timeline) {
            CHECK(status == KHAOZ_ERROR_OUT_OF_MEMORY);
            CHECK(refusal.reason == KHAOZ_GPU_REASON_DRIVER);
            CHECK(refusal.driver_result == VK_ERROR_OUT_OF_DEVICE_MEMORY);
        } else {
            CHECK(status == KHAOZ_OK);
        }
    }
}
