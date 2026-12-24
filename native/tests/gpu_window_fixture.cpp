#include "gpu_window_frame_driver.hpp"

#include "gpu/presentation/windowed_api.hpp"
#include "gpu_registry_test_access.hpp"

namespace {

using namespace khaoz::gpu;
using khaoz::gpu::test::frame_driver;
using khaoz::gpu::test::step;
using khaoz::gpu::test::window_driver;

thread_local std::optional<window_driver> driver;
thread_local std::optional<frame_driver> frames;
thread_local khaoz_gpu_handle fixture_device{};

VKAPI_ATTR void VKAPI_CALL mixed_adapter_properties(VkPhysicalDevice adapter, VkPhysicalDeviceProperties* properties) {
    window_driver::properties(adapter, properties);
    if (adapter == window_driver::first())
        std::snprintf(properties->deviceName, sizeof(properties->deviceName), "%s", "SwiftShader");
}

khaoz_gpu_handle open_fixture(const khaoz_gpu_device_windowed_desc& request, device_open_options options,
                              std::unique_ptr<window_lease>) {
    auto startup = request.startup.legacy;
    startup.validation = KHAOZ_GPU_VALIDATION_PROBE;
    return khaoz::vulkan::open_windowed_gpu_device(startup, options, window_driver::lease(), window_driver::loader);
}

} // namespace

extern "C" KHAOZ_API void KHAOZ_CALL khaoz_test_begin_window_admission(uint32_t scenario) {
    if (scenario >= 4 && scenario <= 10) {
        auto& active = frames.emplace();
        active.hold_next_acquire = scenario == 5;
        active.admission.maintenance = scenario != 8;
        if (scenario == 9)
            active.next_present_result = VK_ERROR_SURFACE_LOST_KHR;
        if (scenario == 10)
            active.next_present_result = VK_ERROR_DEVICE_LOST;
        if (scenario == 6) {
            active.complete_on_submit = false;
            active.on_timeline_wait = [](uint64_t through) {
                frame_driver::active->completed = through;
                registry_test_access::fail_next_owned_reserve(registry());
            };
        }
        if (scenario == 7) {
            active.admission.first_presents = true;
            active.admission.first_device_type = VK_PHYSICAL_DEVICE_TYPE_CPU;
            active.admission.first_driver_id = VK_DRIVER_ID_GOOGLE_SWIFTSHADER;
            active.admission.presentation_instance_proc = [](std::string_view name) {
                return name == "vkGetPhysicalDeviceProperties" ? window_driver::command(mixed_adapter_properties)
                                                               : frame_driver::instance_proc(name);
            };
        }
        return;
    }
    auto& active = driver.emplace();
    if (scenario == 11) {
        active.surface_extensions = false;
        active.instance_result = VK_ERROR_INCOMPATIBLE_DRIVER;
        return;
    }
    if (scenario == 12) {
        active.adapter_count = 0;
        active.count_result = VK_ERROR_INITIALIZATION_FAILED;
        return;
    }
    active.fail_idle = (scenario & 1u) != 0;
    active.first_has_swapchain = (scenario & 2u) == 0;
    active.second_presents = (scenario & 2u) == 0;
}

extern "C" KHAOZ_API void KHAOZ_CALL khaoz_test_complete_window_acquire() {
    if (frames)
        frames->complete_acquire();
}

extern "C" KHAOZ_API khaoz_status KHAOZ_CALL khaoz_test_create_windowed(const khaoz_gpu_device_windowed_desc* request,
                                                                        khaoz_gpu_handle* device,
                                                                        khaoz_gpu_refusal* refusal) {
    if (!driver && !frames)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const auto status = create_windowed_device(request, device, refusal, open_fixture);
    fixture_device = status == KHAOZ_OK && device != nullptr ? *device : 0;
    return status;
}

extern "C" KHAOZ_API uint32_t KHAOZ_CALL khaoz_test_window_admission_released() {
    if (frames) {
        const auto steps = frames->admission.recorded_lifecycle();
        return !steps.empty() && steps.back() == step::release ? 1u : 0u;
    }
    if (!driver || fixture_device != 0 || driver->idle_attempted)
        return 0;
    const auto steps = driver->recorded_lifecycle();
    return !steps.empty() && steps.back() == step::release ? 1u : 0u;
}

extern "C" KHAOZ_API void KHAOZ_CALL khaoz_test_end_window_admission() {
    if (fixture_device != 0) {
        if (driver)
            driver->fail_idle = false;
        if (frames)
            frames->complete_acquire();
        const auto result = khaoz_gpu_device_destroy(fixture_device, nullptr);
        if (result != KHAOZ_OK && !(frames && result == KHAOZ_ERROR_STALE_HANDLE))
            std::terminate();
    }
    fixture_device = 0;
    frames.reset();
    driver.reset();
}
