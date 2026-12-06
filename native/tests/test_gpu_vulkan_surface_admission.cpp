#include "gpu/dispatch.hpp"
#include "gpu/vulkan/surface_admission.hpp"

#include <doctest/doctest.h>

#include <array>
#include <bit>
#include <cstdio>
#include <ostream>
#include <string_view>

namespace {
using namespace khaoz::gpu;
using namespace khaoz::vulkan;

constexpr auto graphics_compute = VK_QUEUE_GRAPHICS_BIT | VK_QUEUE_COMPUTE_BIT;
constexpr auto query_adapter = [] { return std::bit_cast<VkPhysicalDevice>(uintptr_t{13}); };
constexpr auto query_surface = [] { return std::bit_cast<VkSurfaceKHR>(uint64_t{14}); };

VkExtensionProperties extension(const char* name) {
    VkExtensionProperties result{};
    std::snprintf(result.extensionName, sizeof(result.extensionName), "%s", name);
    return result;
}

struct surface_driver {
    static constexpr auto layout = std::array{
        VkQueueFamilyProperties{graphics_compute, 0, 32, {}},
        VkQueueFamilyProperties{graphics_compute, 1, 32, {}},
        VkQueueFamilyProperties{graphics_compute, 1, 64, {}},
        VkQueueFamilyProperties{VK_QUEUE_TRANSFER_BIT, 1, 0, {}},
    };

    std::array<VkBool32, layout.size()> presenting{};
    VkFormat format{VK_FORMAT_B8G8R8A8_UNORM};
    bool has_modes{true};
    VkResult support_result{VK_SUCCESS};

    static inline thread_local const surface_driver* current{};
    static VKAPI_ATTR VkResult VKAPI_CALL support(VkPhysicalDevice adapter, uint32_t family, VkSurfaceKHR surface,
                                                  VkBool32* value) {
        CHECK(adapter == query_adapter());
        CHECK(surface == query_surface());
        REQUIRE(family < layout.size());
        REQUIRE(layout.at(family).queueCount != 0);
        *value = current->presenting.at(family);
        return current->support_result;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL formats(VkPhysicalDevice, VkSurfaceKHR, uint32_t* count,
                                                  VkSurfaceFormatKHR* values) {
        *count = 1;
        if (values != nullptr)
            *values = {current->format, VK_COLOR_SPACE_SRGB_NONLINEAR_KHR};
        return VK_SUCCESS;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL modes(VkPhysicalDevice, VkSurfaceKHR, uint32_t* count,
                                                VkPresentModeKHR* values) {
        *count = current->has_modes ? 1u : 0u;
        if (values != nullptr)
            *values = VK_PRESENT_MODE_FIFO_KHR;
        return VK_SUCCESS;
    }

    surface_admission admit(bool has_swapchain = true) const {
        const std::array extensions{extension(VK_KHR_SWAPCHAIN_EXTENSION_NAME)};
        const auto available = std::span<const VkExtensionProperties>{extensions};
        VolkInstanceTable api{};
        api.vkGetPhysicalDeviceSurfaceSupportKHR = support;
        api.vkGetPhysicalDeviceSurfaceFormatsKHR = formats;
        api.vkGetPhysicalDeviceSurfacePresentModesKHR = modes;
        current = this;
        const surface_candidate candidate{query_adapter(), query_surface(), layout,
                                          has_swapchain ? available : available.first(0)};
        return inspect_surface(api, candidate);
    }
};

} // namespace

TEST_SUITE("GpuVulkanSurfaceAdmission") {

    TEST_CASE("WindowExtensionsRequireEachLeaseExtension") {
        constexpr std::array names{"VK_KHR_surface", "VK_KHR_xlib_surface"};
        const window_extension_request request{KHAOZ_GPU_WINDOW_XLIB, names};
        const std::array available{extension("VK_KHR_surface"), extension("VK_KHR_xlib_surface"),
                                   extension("VK_KHR_wayland_surface")};
        const auto selected = window_instance_extensions(request, available);
        REQUIRE(selected.size() == 2);
        CHECK(std::string_view(selected[0]) == "VK_KHR_surface");
        CHECK(std::string_view(selected[1]) == "VK_KHR_xlib_surface");
        for (size_t offset : {0u, 1u}) {
            khaoz_gpu_refusal refusal{};
            CHECK(call(&refusal, [&] {
                      static_cast<void>(window_instance_extensions(request, std::span{available}.subspan(offset, 1)));
                  }) == KHAOZ_ERROR_UNSUPPORTED);
            CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_INSTANCE_EXTENSION);
            CHECK(refusal.actual_kind == KHAOZ_GPU_WINDOW_XLIB);
            CHECK(refusal.invalid_value == static_cast<uint32_t>(offset == 0 ? 2u : 1u));
        }
    }

    TEST_CASE("WindowQueuesPreferACombinedFamilyEvenAfterSplitIsPossible") {
        const auto result = surface_driver{.presenting = {VK_FALSE, VK_FALSE, VK_TRUE, VK_TRUE}}.admit();
        REQUIRE(result.reason == KHAOZ_GPU_REASON_NONE);
        CHECK(result.graphics_family == 2);
        CHECK(result.present_family == 2);
        REQUIRE(result.support.size() == 3);
        CHECK(result.support[0].family == 1);
        CHECK_FALSE(result.support[0].presents);
        CHECK(result.support[1].family == 2);
        CHECK(result.support[1].presents);
        CHECK(result.support[2].family == 3);
        CHECK(result.support[2].presents);
    }

    TEST_CASE("WindowQueuesKeepDistinctGraphicsAndPresentFamilies") {
        const auto result = surface_driver{.presenting = {VK_FALSE, VK_FALSE, VK_FALSE, VK_TRUE}}.admit();
        REQUIRE(result.reason == KHAOZ_GPU_REASON_NONE);
        CHECK(result.graphics_family == 1);
        CHECK(result.present_family == 3);
    }

    TEST_CASE("WindowQueuesRejectAnAdapterWithoutSwapchain") {
        const surface_driver driver{.presenting = {VK_FALSE, VK_TRUE, VK_FALSE, VK_FALSE}};
        REQUIRE(driver.admit().reason == KHAOZ_GPU_REASON_NONE);
        CHECK(driver.admit(false).reason == KHAOZ_GPU_REASON_WINDOW_SWAPCHAIN_EXTENSION);
    }

    TEST_CASE("WindowQueuesRejectAQueueWithoutSurfaceSupport") {
        surface_driver driver{.presenting = {VK_FALSE, VK_TRUE, VK_FALSE, VK_FALSE}};
        REQUIRE(driver.admit().reason == KHAOZ_GPU_REASON_NONE);
        driver.presenting[1] = VK_FALSE;
        CHECK(driver.admit().reason == KHAOZ_GPU_REASON_WINDOW_PRESENT_QUEUE);
    }

    TEST_CASE("WindowQueuesRejectAnUnusableSurfaceProfile") {
        surface_driver driver{.presenting = {VK_FALSE, VK_TRUE, VK_FALSE, VK_FALSE}};
        REQUIRE(driver.admit().reason == KHAOZ_GPU_REASON_NONE);
        SUBCASE("unnameable format") { driver.format = VK_FORMAT_A2R10G10B10_UNORM_PACK32; }
        SUBCASE("no present modes") { driver.has_modes = false; }
        CHECK(driver.admit().reason == KHAOZ_GPU_REASON_WINDOW_SURFACE_PROFILE);
    }

    TEST_CASE("WindowQueueQueryPreservesTheVulkanFailure") {
        surface_driver driver{.presenting = {VK_FALSE, VK_TRUE, VK_FALSE, VK_FALSE}};
        REQUIRE(driver.admit().reason == KHAOZ_GPU_REASON_NONE);
        driver.support_result = VK_ERROR_SURFACE_LOST_KHR;
        khaoz_gpu_refusal refusal{};
        CHECK(call(&refusal, [&] { static_cast<void>(driver.admit()); }) == KHAOZ_ERROR_INTERNAL);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_DRIVER);
        CHECK(refusal.driver_result == VK_ERROR_SURFACE_LOST_KHR);
        REQUIRE(refusal.driver_call != nullptr);
        CHECK(std::string_view(refusal.driver_call) == "vkGetPhysicalDeviceSurfaceSupportKHR");
    }
}
