#include "gpu/dispatch.hpp"
#include "gpu/vulkan/device.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bit>
#include <cstdio>
#include <cstring>
#include <string_view>

namespace {
using namespace khaoz::gpu;
using namespace khaoz::vulkan;

template <class Handle> Handle token(uintptr_t value) { return std::bit_cast<Handle>(value); }

enum class step : uint8_t {
    acquire,
    instance,
    surface,
    device,
    timeline,
    destroy_timeline,
    destroy_device,
    destroy_surface,
    destroy_instance,
    release
};

struct window_driver {
    std::array<step, 10> lifecycle{};
    size_t lifecycle_size{};
    bool first_presents{};
    bool second_presents{true};
    bool split{true};
    bool has_swapchain{true};
    bool fail_timeline{};
    bool swapchain_enabled{};
    std::vector<uint32_t> queue_families;
    static inline thread_local window_driver* current{};

    window_driver() { current = this; }
    ~window_driver() { current = nullptr; }

    window_driver(const window_driver&) = delete;
    window_driver& operator=(const window_driver&) = delete;
    void record(step event) noexcept {
        if (lifecycle_size == lifecycle.size())
            std::terminate();
        lifecycle[lifecycle_size++] = event;
    }

    std::span<const step> recorded_lifecycle() const noexcept { return std::span{lifecycle}.first(lifecycle_size); }

    static VkPhysicalDevice first() { return token<VkPhysicalDevice>(10); }
    static VkPhysicalDevice second() { return token<VkPhysicalDevice>(11); }

    static VKAPI_ATTR VkResult VKAPI_CALL version(uint32_t* out) {
        *out = VK_API_VERSION_1_3;
        return VK_SUCCESS;
    }

    static void extension(VkExtensionProperties& result, const char* name) {
        result = {};
        std::snprintf(result.extensionName, sizeof(result.extensionName), "%s", name);
    }

    static VKAPI_ATTR VkResult VKAPI_CALL instance_extensions(const char*, uint32_t* count,
                                                              VkExtensionProperties* out) {
        *count = 2;
        if (out != nullptr) {
            extension(out[0], VK_KHR_SURFACE_EXTENSION_NAME);
            extension(out[1], "VK_KHR_xlib_surface");
        }
        return VK_SUCCESS;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL create_instance(const VkInstanceCreateInfo* desc,
                                                          const VkAllocationCallbacks*, VkInstance* out) {
        const std::span enabled{desc->ppEnabledExtensionNames, desc->enabledExtensionCount};
        CHECK(std::ranges::find(enabled, std::string_view("VK_KHR_surface")) != enabled.end());
        CHECK(std::ranges::find(enabled, std::string_view("VK_KHR_xlib_surface")) != enabled.end());
        current->record(step::instance);
        *out = token<VkInstance>(1);
        return VK_SUCCESS;
    }

    static VKAPI_ATTR void VKAPI_CALL destroy_instance(VkInstance, const VkAllocationCallbacks*) {
        current->record(step::destroy_instance);
    }

    static VKAPI_ATTR VkResult VKAPI_CALL enumerate_adapters(VkInstance, uint32_t* count, VkPhysicalDevice* out) {
        *count = 2;
        if (out != nullptr) {
            out[0] = first();
            out[1] = second();
        }
        return VK_SUCCESS;
    }

    static VKAPI_ATTR void VKAPI_CALL properties(VkPhysicalDevice gpu, VkPhysicalDeviceProperties* out) {
        *out = {};
        out->apiVersion = VK_API_VERSION_1_3;
        out->limits.bufferImageGranularity = 64;
        out->limits.nonCoherentAtomSize = 64;
        const bool discrete = gpu == first();
        out->deviceType = discrete ? VK_PHYSICAL_DEVICE_TYPE_DISCRETE_GPU : VK_PHYSICAL_DEVICE_TYPE_CPU;
        std::snprintf(out->deviceName, sizeof(out->deviceName), "%s", discrete ? "Discrete" : "Software");
    }

    static VKAPI_ATTR void VKAPI_CALL properties2(VkPhysicalDevice gpu, VkPhysicalDeviceProperties2* out) {
        properties(gpu, &out->properties);
    }

    static VKAPI_ATTR void VKAPI_CALL memory(VkPhysicalDevice, VkPhysicalDeviceMemoryProperties* out) {
        *out = {};
        out->memoryTypeCount = 1;
        out->memoryTypes[0].propertyFlags = VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT;
        out->memoryHeapCount = 1;
        out->memoryHeaps[0].size = VkDeviceSize{1024} * 1024;
    }

    static VKAPI_ATTR void VKAPI_CALL features(VkPhysicalDevice, VkPhysicalDeviceFeatures* out) { *out = {}; }

    static VKAPI_ATTR void VKAPI_CALL features2(VkPhysicalDevice, VkPhysicalDeviceFeatures2* out) {
        auto* v12 = static_cast<VkPhysicalDeviceVulkan12Features*>(out->pNext);
        auto* v13 = static_cast<VkPhysicalDeviceVulkan13Features*>(v12->pNext);
        v12->timelineSemaphore = VK_TRUE;
        v13->synchronization2 = VK_TRUE;
        v13->dynamicRendering = VK_TRUE;
    }

    static VKAPI_ATTR void VKAPI_CALL queues(VkPhysicalDevice, uint32_t* count, VkQueueFamilyProperties* out) {
        *count = 2;
        if (out != nullptr) {
            out[0] = {VK_QUEUE_GRAPHICS_BIT | VK_QUEUE_COMPUTE_BIT, 1, 48, {}};
            out[1] = {VK_QUEUE_TRANSFER_BIT, 1, 0, {}};
        }
    }

    static VKAPI_ATTR VkResult VKAPI_CALL device_extensions(VkPhysicalDevice, const char*, uint32_t* count,
                                                            VkExtensionProperties* out) {
        *count = current->has_swapchain ? 1u : 0u;
        if (out != nullptr)
            extension(*out, VK_KHR_SWAPCHAIN_EXTENSION_NAME);
        return VK_SUCCESS;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL surface_support(VkPhysicalDevice gpu, uint32_t family, VkSurfaceKHR surface,
                                                          VkBool32* out) {
        CHECK(surface == token<VkSurfaceKHR>(2));
        const bool presents = gpu == first() ? current->first_presents : current->second_presents;
        *out = presents && family == static_cast<uint32_t>(current->split) ? VK_TRUE : VK_FALSE;
        return VK_SUCCESS;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL formats(VkPhysicalDevice, VkSurfaceKHR, uint32_t* count,
                                                  VkSurfaceFormatKHR* out) {
        *count = 1;
        if (out != nullptr)
            *out = {VK_FORMAT_B8G8R8A8_UNORM, VK_COLOR_SPACE_SRGB_NONLINEAR_KHR};
        return VK_SUCCESS;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL modes(VkPhysicalDevice, VkSurfaceKHR, uint32_t* count,
                                                VkPresentModeKHR* out) {
        *count = 1;
        if (out != nullptr)
            *out = VK_PRESENT_MODE_FIFO_KHR;
        return VK_SUCCESS;
    }

    static VKAPI_ATTR void VKAPI_CALL format(VkPhysicalDevice, VkFormat, VkFormatProperties* out) { *out = {}; }

    static VKAPI_ATTR VkResult VKAPI_CALL image_format(VkPhysicalDevice, VkFormat, VkImageType, VkImageTiling,
                                                       VkImageUsageFlags, VkImageCreateFlags,
                                                       VkImageFormatProperties*) {
        return VK_ERROR_FORMAT_NOT_SUPPORTED;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL create_device(VkPhysicalDevice gpu, const VkDeviceCreateInfo* desc,
                                                        const VkAllocationCallbacks*, VkDevice* out) {
        const std::span enabled{desc->ppEnabledExtensionNames, desc->enabledExtensionCount};
        current->swapchain_enabled =
            std::ranges::find(enabled, std::string_view(VK_KHR_SWAPCHAIN_EXTENSION_NAME)) != enabled.end();
        for (const auto& queue : std::span{desc->pQueueCreateInfos, desc->queueCreateInfoCount})
            current->queue_families.push_back(queue.queueFamilyIndex);
        current->record(step::device);
        *out = token<VkDevice>(gpu == first() ? 3 : 4);
        return VK_SUCCESS;
    }

    static VKAPI_ATTR void VKAPI_CALL queue(VkDevice, uint32_t family, uint32_t, VkQueue* out) {
        *out = token<VkQueue>(20u + family);
    }

    static VKAPI_ATTR VkResult VKAPI_CALL create_timeline(VkDevice, const VkSemaphoreCreateInfo*,
                                                          const VkAllocationCallbacks*, VkSemaphore* out) {
        if (current->fail_timeline)
            return VK_ERROR_OUT_OF_DEVICE_MEMORY;
        current->record(step::timeline);
        *out = token<VkSemaphore>(5);
        return VK_SUCCESS;
    }

    static VKAPI_ATTR void VKAPI_CALL destroy_timeline(VkDevice, VkSemaphore, const VkAllocationCallbacks*) {
        current->record(step::destroy_timeline);
    }

    static VKAPI_ATTR void VKAPI_CALL destroy_device(VkDevice, const VkAllocationCallbacks*) {
        current->record(step::destroy_device);
    }

    template <class F> static PFN_vkVoidFunction command(F address) {
        // NOLINTNEXTLINE(bugprone-bitwise-pointer-cast) Each fake command has its registered Vulkan signature.
        return std::bit_cast<PFN_vkVoidFunction>(address);
    }

    static VKAPI_ATTR void VKAPI_CALL unused_allocator_command() { std::terminate(); }

    static VKAPI_ATTR PFN_vkVoidFunction VKAPI_CALL device_proc(VkDevice, const char* name) {
        const std::string_view symbol{name};
        if (symbol == "vkGetDeviceQueue")
            return command(queue);
        if (symbol == "vkCreateSemaphore")
            return command(create_timeline);
        if (symbol == "vkDestroySemaphore")
            return command(destroy_timeline);
        if (symbol == "vkDestroyDevice")
            return command(destroy_device);
        constexpr std::array<std::string_view, 20> required_by_vma{"vkAllocateMemory",
                                                                   "vkFreeMemory",
                                                                   "vkMapMemory",
                                                                   "vkUnmapMemory",
                                                                   "vkFlushMappedMemoryRanges",
                                                                   "vkInvalidateMappedMemoryRanges",
                                                                   "vkBindBufferMemory",
                                                                   "vkBindImageMemory",
                                                                   "vkGetBufferMemoryRequirements",
                                                                   "vkGetImageMemoryRequirements",
                                                                   "vkCreateBuffer",
                                                                   "vkDestroyBuffer",
                                                                   "vkCreateImage",
                                                                   "vkDestroyImage",
                                                                   "vkCmdCopyBuffer",
                                                                   "vkGetBufferMemoryRequirements2",
                                                                   "vkGetImageMemoryRequirements2",
                                                                   "vkBindBufferMemory2",
                                                                   "vkBindImageMemory2",
                                                                   "vkGetDeviceBufferMemoryRequirements"};
        if (std::ranges::find(required_by_vma, symbol) != required_by_vma.end() ||
            symbol == "vkGetDeviceImageMemoryRequirements")
            return command(unused_allocator_command);
        return nullptr;
    }

    static VKAPI_ATTR PFN_vkVoidFunction VKAPI_CALL loader(VkInstance, const char* name) {
        const std::string_view symbol{name};
        if (symbol == "vkEnumerateInstanceVersion")
            return command(version);
        if (symbol == "vkEnumerateInstanceExtensionProperties")
            return command(instance_extensions);
        if (symbol == "vkCreateInstance")
            return command(create_instance);
        if (symbol == "vkDestroyInstance")
            return command(destroy_instance);
        if (symbol == "vkEnumeratePhysicalDevices")
            return command(enumerate_adapters);
        if (symbol == "vkGetPhysicalDeviceProperties")
            return command(properties);
        if (symbol == "vkGetPhysicalDeviceProperties2")
            return command(properties2);
        if (symbol == "vkGetPhysicalDeviceQueueFamilyProperties")
            return command(queues);
        if (symbol == "vkGetPhysicalDeviceMemoryProperties")
            return command(memory);
        if (symbol == "vkGetPhysicalDeviceFeatures")
            return command(features);
        if (symbol == "vkGetPhysicalDeviceFeatures2")
            return command(features2);
        if (symbol == "vkEnumerateDeviceExtensionProperties")
            return command(device_extensions);
        if (symbol == "vkGetPhysicalDeviceSurfaceSupportKHR")
            return command(surface_support);
        if (symbol == "vkGetPhysicalDeviceSurfaceFormatsKHR")
            return command(formats);
        if (symbol == "vkGetPhysicalDeviceSurfacePresentModesKHR")
            return command(modes);
        if (symbol == "vkGetPhysicalDeviceFormatProperties")
            return command(format);
        if (symbol == "vkGetPhysicalDeviceImageFormatProperties")
            return command(image_format);
        if (symbol == "vkCreateDevice")
            return command(create_device);
        if (symbol == "vkGetDeviceProcAddr")
            return command(device_proc);
        return nullptr;
    }

    static std::unique_ptr<window_lease> lease() {
        const window_host host{
            .owner = std::this_thread::get_id(),
            .kind = KHAOZ_GPU_WINDOW_XLIB,
            .pixels = {},
            .retain =
                [](const window_host&, window_acquisition& pending) {
                    current->record(step::acquire);
                    pending.acquired();
                },
            .release = [](const window_host&) noexcept { current->record(step::release); },
            .vulkan = {.extensions = [](const window_host&) -> std::span<const char* const> {
                           static constexpr std::array names{VK_KHR_SURFACE_EXTENSION_NAME, "VK_KHR_xlib_surface"};
                           return names;
                       },
                       .create =
                           [](const window_host&, PFN_vkGetInstanceProcAddr proc, VkInstance instance,
                              const VkAllocationCallbacks* allocator, VkSurfaceKHR* out) {
                               CHECK(proc == loader);
                               CHECK(instance == token<VkInstance>(1));
                               CHECK(allocator == nullptr);
                               current->record(step::surface);
                               *out = token<VkSurfaceKHR>(2);
                               return surface_creation_result{VK_SUCCESS, "vkCreateXlibSurfaceKHR"};
                           },
                       .destroy = [](const window_host&, PFN_vkGetInstanceProcAddr, VkInstance,
                                     const VkAllocationCallbacks*,
                                     VkSurfaceKHR) noexcept { current->record(step::destroy_surface); }}};
        return std::make_unique<window_lease>(host, host.kind);
    }

    static khaoz_gpu_device_desc request() {
        khaoz_gpu_device_desc desc{};
        desc.validation = KHAOZ_GPU_VALIDATION_PROBE;
        desc.select_adapter = [](const khaoz_gpu_adapter* options, uint32_t size, void*) -> int32_t {
            REQUIRE(size == 2);
            CHECK(options[0].adapter_class == KHAOZ_GPU_ADAPTER_DISCRETE);
            CHECK(options[1].adapter_class == KHAOZ_GPU_ADAPTER_CPU);
            if (options[0].rejection == nullptr)
                return 0;
            return options[1].rejection == nullptr ? 1 : -1;
        };
        return desc;
    }
};

} // namespace

TEST_SUITE("GpuVulkanWindowLifetime") {

    TEST_CASE("WindowSelectionRanksOnlyAdmittedAdapters") {
        window_driver driver;
        SUBCASE("both eligible") { driver.first_presents = true; }
        SUBCASE("only the second presents") {}
        device opened{3};
        opened.open(driver.request(), driver.lease(), window_driver::loader);
        CHECK(opened.physical.handle == (driver.first_presents ? driver.first() : driver.second()));
        CHECK(driver.swapchain_enabled);
        CHECK(driver.queue_families == std::vector<uint32_t>{0, 1});
        CHECK(opened.present_queue() == token<VkQueue>(21));
        CHECK(opened.physical.timestamp_valid_bits == 48);
    }

    TEST_CASE("WindowLogicalDeviceUsesOneQueueForCombinedFamilies") {
        window_driver driver;
        driver.split = false;
        device opened{3};
        opened.open(driver.request(), driver.lease(), window_driver::loader);
        CHECK(driver.queue_families == std::vector<uint32_t>{0});
        CHECK(opened.present_queue() == token<VkQueue>(20));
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
