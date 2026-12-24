#pragma once

#include "gpu/dispatch.hpp"
#include "gpu/vulkan/device.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cstdio>
#include <cstring>
#include <string_view>

namespace khaoz::gpu::test {
using namespace khaoz::gpu;
using namespace khaoz::vulkan;

template <class Handle> Handle window_token(uintptr_t value) { return std::bit_cast<Handle>(value); }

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
    bool first_has_swapchain{true};
    bool fail_timeline{};
    bool fail_idle{};
    bool moltenvk_timestamps{};
    bool idle_attempted{};
    bool swapchain_enabled{};
    bool maintenance{true};
    bool surface_extensions{true};
    bool surface_formats{true};
    VkResult instance_result{VK_SUCCESS};
    uint32_t adapter_count{2};
    VkResult count_result{VK_SUCCESS};
    VkResult list_result{VK_SUCCESS};
    VkPhysicalDeviceType first_device_type{VK_PHYSICAL_DEVICE_TYPE_DISCRETE_GPU};
    VkDriverId first_driver_id{VK_DRIVER_ID_MAX_ENUM};
    VkFormat window_format{VK_FORMAT_B8G8R8A8_UNORM};
    std::vector<uint32_t> queue_families;
    drawable_pixels pixels{};
    PFN_vkVoidFunction (*presentation_proc)(std::string_view){};
    PFN_vkVoidFunction (*presentation_instance_proc)(std::string_view){};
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

    static VkPhysicalDevice first() { return window_token<VkPhysicalDevice>(10); }
    static VkPhysicalDevice second() { return window_token<VkPhysicalDevice>(11); }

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
        if (!current->surface_extensions) {
            *count = 1;
            if (out != nullptr)
                extension(*out, VK_KHR_PORTABILITY_ENUMERATION_EXTENSION_NAME);
            return VK_SUCCESS;
        }
        *count = current->maintenance ? 4u : 2u;
        if (out != nullptr) {
            extension(out[0], VK_KHR_SURFACE_EXTENSION_NAME);
            extension(out[1], "VK_KHR_xlib_surface");
            if (current->maintenance) {
                extension(out[2], VK_KHR_GET_SURFACE_CAPABILITIES_2_EXTENSION_NAME);
                extension(out[3], VK_KHR_SURFACE_MAINTENANCE_1_EXTENSION_NAME);
            }
        }
        return VK_SUCCESS;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL create_instance(const VkInstanceCreateInfo* desc,
                                                          const VkAllocationCallbacks*, VkInstance* out) {
        if (current->instance_result != VK_SUCCESS)
            return current->instance_result;
        const std::span enabled{desc->ppEnabledExtensionNames, desc->enabledExtensionCount};
        if (!current->surface_extensions) {
            // A loader ignores a portability driver unless the instance asks for it.
            if ((desc->flags & abi_u32(VK_INSTANCE_CREATE_ENUMERATE_PORTABILITY_BIT_KHR)) == 0)
                return VK_ERROR_INCOMPATIBLE_DRIVER;
        } else if (std::ranges::find(enabled, std::string_view("VK_KHR_surface")) == enabled.end() ||
                   std::ranges::find(enabled, std::string_view("VK_KHR_xlib_surface")) == enabled.end())
            return VK_ERROR_EXTENSION_NOT_PRESENT;
        current->record(step::instance);
        *out = window_token<VkInstance>(1);
        return VK_SUCCESS;
    }

    static VKAPI_ATTR void VKAPI_CALL destroy_instance(VkInstance, const VkAllocationCallbacks*) {
        current->record(step::destroy_instance);
    }

    static VKAPI_ATTR VkResult VKAPI_CALL enumerate_adapters(VkInstance, uint32_t* count, VkPhysicalDevice* out) {
        *count = current->adapter_count;
        if (out == nullptr)
            return current->count_result;
        out[0] = first();
        out[1] = second();
        return current->list_result;
    }

    static VKAPI_ATTR void VKAPI_CALL properties(VkPhysicalDevice gpu, VkPhysicalDeviceProperties* out) {
        *out = {};
        out->apiVersion = VK_API_VERSION_1_3;
        out->limits.bufferImageGranularity = 64;
        out->limits.nonCoherentAtomSize = 64;
        out->limits.maxSamplerAnisotropy = 1.0f;
        out->limits.timestampPeriod = current->moltenvk_timestamps ? 1.0f : 0.0f;
        out->limits.maxMemoryAllocationCount = 4096;
        out->limits.framebufferColorSampleCounts = VK_SAMPLE_COUNT_1_BIT;
        const bool primary = gpu == first();
        out->deviceType = primary ? current->first_device_type : VK_PHYSICAL_DEVICE_TYPE_CPU;
        std::snprintf(out->deviceName, sizeof(out->deviceName), "%s", primary ? "Discrete" : "llvmpipe");
    }

    static VKAPI_ATTR void VKAPI_CALL properties2(VkPhysicalDevice gpu, VkPhysicalDeviceProperties2* out) {
        properties(gpu, &out->properties);
        const VkDriverId driver = current->moltenvk_timestamps ? VK_DRIVER_ID_MOLTENVK
                                  : gpu == first()            ? current->first_driver_id
                                                              : VK_DRIVER_ID_MAX_ENUM;
        for (void* next = out->pNext; next != nullptr; next = static_cast<VkBaseOutStructure*>(next)->pNext) {
            if (static_cast<VkBaseOutStructure*>(next)->sType == VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_DRIVER_PROPERTIES)
                static_cast<VkPhysicalDeviceDriverProperties*>(next)->driverID = driver;
        }
    }

    static VKAPI_ATTR void VKAPI_CALL memory(VkPhysicalDevice, VkPhysicalDeviceMemoryProperties* out) {
        *out = {};
        out->memoryTypeCount = 1;
        out->memoryTypes[0].propertyFlags = abi_u32(VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT) |
                                            abi_u32(VK_MEMORY_PROPERTY_HOST_COHERENT_BIT) |
                                            abi_u32(VK_MEMORY_PROPERTY_DEVICE_LOCAL_BIT);
        out->memoryHeapCount = 1;
        out->memoryHeaps[0] = {VkDeviceSize{512} * 1024 * 1024, VK_MEMORY_HEAP_DEVICE_LOCAL_BIT};
    }

    static VKAPI_ATTR void VKAPI_CALL features(VkPhysicalDevice, VkPhysicalDeviceFeatures* out) { *out = {}; }

    static VKAPI_ATTR void VKAPI_CALL features2(VkPhysicalDevice, VkPhysicalDeviceFeatures2* out) {
        const auto* base = static_cast<const VkBaseOutStructure*>(out->pNext);
        if (base->sType == VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_SWAPCHAIN_MAINTENANCE_1_FEATURES_KHR) {
            static_cast<VkPhysicalDeviceSwapchainMaintenance1FeaturesKHR*>(out->pNext)->swapchainMaintenance1 =
                current->maintenance ? VK_TRUE : VK_FALSE;
            return;
        }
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

    static VKAPI_ATTR VkResult VKAPI_CALL device_extensions(VkPhysicalDevice adapter, const char*, uint32_t* count,
                                                            VkExtensionProperties* out) {
        *count = current->has_swapchain && (adapter != first() || current->first_has_swapchain)
                     ? (current->maintenance ? 2u : 1u)
                     : 0u;
        if (out != nullptr) {
            extension(*out, VK_KHR_SWAPCHAIN_EXTENSION_NAME);
            if (*count == 2)
                extension(out[1], VK_KHR_SWAPCHAIN_MAINTENANCE_1_EXTENSION_NAME);
        }
        return VK_SUCCESS;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL surface_support(VkPhysicalDevice gpu, uint32_t family, VkSurfaceKHR surface,
                                                          VkBool32* out) {
        if (surface != window_token<VkSurfaceKHR>(2))
            return VK_ERROR_SURFACE_LOST_KHR;
        const bool presents = gpu == first() ? current->first_presents : current->second_presents;
        *out = presents && family == static_cast<uint32_t>(current->split) ? VK_TRUE : VK_FALSE;
        return VK_SUCCESS;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL formats(VkPhysicalDevice, VkSurfaceKHR, uint32_t* count,
                                                  VkSurfaceFormatKHR* out) {
        *count = 1;
        if (out != nullptr)
            *out = {current->window_format, VK_COLOR_SPACE_SRGB_NONLINEAR_KHR};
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

    static VKAPI_ATTR VkResult VKAPI_CALL image_format(VkPhysicalDevice, VkFormat format, VkImageType, VkImageTiling,
                                                       VkImageUsageFlags, VkImageCreateFlags,
                                                       VkImageFormatProperties* properties) {
        if (format != VK_FORMAT_B8G8R8A8_UNORM && format != VK_FORMAT_R8G8B8A8_UNORM)
            return VK_ERROR_FORMAT_NOT_SUPPORTED;
        *properties = {{2048, 2048, 1}, 1, 1, VK_SAMPLE_COUNT_1_BIT, 16'777'216};
        return VK_SUCCESS;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL create_device(VkPhysicalDevice gpu, const VkDeviceCreateInfo* desc,
                                                        const VkAllocationCallbacks*, VkDevice* out) {
        const std::span enabled{desc->ppEnabledExtensionNames, desc->enabledExtensionCount};
        current->swapchain_enabled =
            std::ranges::find(enabled, std::string_view(VK_KHR_SWAPCHAIN_EXTENSION_NAME)) != enabled.end();
        for (const auto& queue : std::span{desc->pQueueCreateInfos, desc->queueCreateInfoCount})
            current->queue_families.push_back(queue.queueFamilyIndex);
        current->record(step::device);
        *out = window_token<VkDevice>(gpu == first() ? 3 : 4);
        return VK_SUCCESS;
    }

    static VKAPI_ATTR void VKAPI_CALL queue(VkDevice, uint32_t family, uint32_t, VkQueue* out) {
        *out = window_token<VkQueue>(20u + family);
    }

    static VKAPI_ATTR VkResult VKAPI_CALL create_timeline(VkDevice, const VkSemaphoreCreateInfo*,
                                                          const VkAllocationCallbacks*, VkSemaphore* out) {
        if (current->fail_timeline)
            return VK_ERROR_OUT_OF_DEVICE_MEMORY;
        current->record(step::timeline);
        *out = window_token<VkSemaphore>(5);
        return VK_SUCCESS;
    }

    static VKAPI_ATTR void VKAPI_CALL destroy_timeline(VkDevice, VkSemaphore, const VkAllocationCallbacks*) {
        current->record(step::destroy_timeline);
    }

    static VKAPI_ATTR VkResult VKAPI_CALL wait_idle(VkDevice) {
        if (current == nullptr)
            return VK_ERROR_INITIALIZATION_FAILED;
        current->idle_attempted = true;
        return current->fail_idle ? VK_ERROR_OUT_OF_HOST_MEMORY : VK_SUCCESS;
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
        if (current->presentation_proc != nullptr) {
            if (const auto proc = current->presentation_proc(symbol))
                return proc;
        }
        if (symbol == "vkGetDeviceQueue")
            return command(queue);
        if (symbol == "vkCreateSemaphore")
            return command(create_timeline);
        if (symbol == "vkDestroySemaphore")
            return command(destroy_timeline);
        if (symbol == "vkDeviceWaitIdle")
            return command(wait_idle);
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
        if (current->presentation_instance_proc != nullptr) {
            if (const auto proc = current->presentation_instance_proc(symbol))
                return proc;
        }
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
            return current->surface_formats ? command(formats) : nullptr;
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
            .pixels = current->pixels,
            .retain =
                [](const window_host&, window_acquisition& pending) {
                    current->record(step::acquire);
                    pending.acquired();
                },
            .release = [](const window_host&) noexcept { current->record(step::release); },
            .drawable = [](const window_host&) { return current->pixels; },
            .vulkan = {.extensions = [](const window_host&) -> std::span<const char* const> {
                           static constexpr std::array names{VK_KHR_SURFACE_EXTENSION_NAME, "VK_KHR_xlib_surface"};
                           return names;
                       },
                       .create =
                           [](const window_host&, PFN_vkGetInstanceProcAddr proc, VkInstance instance,
                              const VkAllocationCallbacks* allocator, VkSurfaceKHR* out) {
                               if (proc != loader || instance != window_token<VkInstance>(1) || allocator != nullptr)
                                   return surface_creation_result{VK_ERROR_INITIALIZATION_FAILED,
                                                                  "vkCreateXlibSurfaceKHR"};
                               current->record(step::surface);
                               *out = window_token<VkSurfaceKHR>(2);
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
            if (size != 2 || options[0].adapter_class != KHAOZ_GPU_ADAPTER_DISCRETE ||
                options[1].adapter_class != KHAOZ_GPU_ADAPTER_CPU)
                return -1;
            if (options[0].rejection == nullptr)
                return 0;
            return options[1].rejection == nullptr ? 1 : -1;
        };
        return desc;
    }
};

} // namespace khaoz::gpu::test
