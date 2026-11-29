#include "device.hpp"

#include <algorithm>
#include <array>
#include <cstring>
#include <limits>

namespace khaoz::vulkan {
namespace {

using gpu::refuse;

constexpr const char* portability_subset = "VK_KHR_portability_subset";

bool has_extension(const std::vector<VkExtensionProperties>& extensions, const char* name) {
    return std::ranges::any_of(extensions,
                               [name](const auto& ext) { return std::strcmp(ext.extensionName, name) == 0; });
}

} // namespace

void device::open(const khaoz_gpu_device_desc& desc) {
    auto path = loader_environment();
    get_instance_proc_ = module_.open(path ? path->c_str() : nullptr);
    if (get_instance_proc_ == nullptr) {
        refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_LOADER, "The system GPU loader is unavailable");
    }
    volkInitializeCustom(get_instance_proc_);
    create_instance(desc.validation != 0);
    select_adapter(desc.adapter_name);
    create_device();

    VmaVulkanFunctions functions{};
    functions.vkGetInstanceProcAddr = get_instance_proc_;
    functions.vkGetDeviceProcAddr = instance_api_.vkGetDeviceProcAddr;
    VmaAllocatorCreateInfo allocation{};
    allocation.instance = instance_;
    allocation.device = handle;
    allocation.physicalDevice = physical.handle;
    allocation.vulkanApiVersion = api_version;
    allocation.pVulkanFunctions = &functions;
    create_handle(
        allocator, [&](auto* out) { return vmaCreateAllocator(&allocation, out); },
        "Could not create the GPU allocator");
}

void device::create_instance(bool enable_validation) {
    const uint32_t loader_version = volkGetInstanceVersion();
    if (loader_version < api_version || vkCreateInstance == nullptr ||
        vkEnumerateInstanceExtensionProperties == nullptr) {
        refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_LOADER, "The loader does not expose Vulkan 1.3");
    }

    std::vector<VkExtensionProperties> available;
    check(enumerate(available,
                    [](auto* count, auto* extensions) {
                        return vkEnumerateInstanceExtensionProperties(nullptr, count, extensions);
                    }),
          "Could not enumerate instance extensions");

    std::array<const char*, 2> extensions{};
    uint32_t extension_count{};
    auto desc = info<VkInstanceCreateInfo>(VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO);
    if (has_extension(available, VK_KHR_PORTABILITY_ENUMERATION_EXTENSION_NAME)) {
        extensions.at(extension_count++) = VK_KHR_PORTABILITY_ENUMERATION_EXTENSION_NAME;
        desc.flags |= VK_INSTANCE_CREATE_ENUMERATE_PORTABILITY_BIT_KHR;
    }

    auto debug = validation_.create_info();
    if (enable_validation) {
        std::vector<VkLayerProperties> layers;
        if (vkEnumerateInstanceLayerProperties != nullptr) {
            check(enumerate(layers, vkEnumerateInstanceLayerProperties), "Could not enumerate validation layers");
        }
        const bool found = std::ranges::any_of(
            layers, [](const auto& layer) { return std::strcmp(layer.layerName, validation_layer) == 0; });
        if (!found || !has_extension(available, VK_EXT_DEBUG_UTILS_EXTENSION_NAME)) {
            refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_VALIDATION,
                   "The requested validation layer is unavailable");
        }
        extensions.at(extension_count++) = VK_EXT_DEBUG_UTILS_EXTENSION_NAME;
        desc.enabledLayerCount = 1;
        desc.ppEnabledLayerNames = &validation_layer;
        desc.pNext = &debug;
    }

    auto application = info<VkApplicationInfo>(VK_STRUCTURE_TYPE_APPLICATION_INFO);
    application.pApplicationName = "KhaozEngine";
    application.apiVersion = api_version;
    desc.pApplicationInfo = &application;
    desc.enabledExtensionCount = extension_count;
    desc.ppEnabledExtensionNames = extensions.data();
    VkInstance candidate{};
    const VkResult created = vkCreateInstance(&desc, nullptr, &candidate);
    if (created == VK_ERROR_INCOMPATIBLE_DRIVER) {
        refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_NO_DRIVER, "No compatible Vulkan driver is available", 0,
               created);
    }
    if (created == VK_ERROR_LAYER_NOT_PRESENT && enable_validation) {
        refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_VALIDATION, "The requested validation layer could not load", 0,
               created);
    }
    check(created, "Could not create the GPU instance");
    instance_ = candidate;
    volkLoadInstanceTable(&instance_api_, instance_);

    if (enable_validation) {
        create_handle(
            validation_.messenger,
            [&](auto* out) { return instance_api_.vkCreateDebugUtilsMessengerEXT(instance_, &debug, nullptr, out); },
            "Could not create the validation messenger");
    }
}

void device::create_device() {
    const float priority = 1;
    auto queue = info<VkDeviceQueueCreateInfo>(VK_STRUCTURE_TYPE_DEVICE_QUEUE_CREATE_INFO);
    queue.queueFamilyIndex = physical.queue_family;
    queue.queueCount = 1;
    queue.pQueuePriorities = &priority;
    auto features12 = info<VkPhysicalDeviceVulkan12Features>(VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_2_FEATURES);
    features12.timelineSemaphore = VK_TRUE;
    auto features13 = info<VkPhysicalDeviceVulkan13Features>(VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_3_FEATURES);
    features13.synchronization2 = VK_TRUE;
    features12.pNext = &features13;
    auto desc = info<VkDeviceCreateInfo>(VK_STRUCTURE_TYPE_DEVICE_CREATE_INFO);
    desc.pNext = &features12;
    desc.queueCreateInfoCount = 1;
    desc.pQueueCreateInfos = &queue;
    if (physical.portability_subset) {
        desc.enabledExtensionCount = 1;
        desc.ppEnabledExtensionNames = &portability_subset;
    }
    create_handle(
        handle, [&](auto* out) { return instance_api_.vkCreateDevice(physical.handle, &desc, nullptr, out); },
        "Could not create the GPU device");
    volkLoadDeviceTable(&api, handle);
    api.vkGetDeviceQueue(handle, physical.queue_family, 0, &queue_);

    auto type = info<VkSemaphoreTypeCreateInfo>(VK_STRUCTURE_TYPE_SEMAPHORE_TYPE_CREATE_INFO);
    type.semaphoreType = VK_SEMAPHORE_TYPE_TIMELINE;
    auto semaphore = info<VkSemaphoreCreateInfo>(VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO);
    semaphore.pNext = &type;
    create_handle(
        timeline_, [&](auto* out) { return api.vkCreateSemaphore(handle, &semaphore, nullptr, out); },
        "Could not create the completion timeline");
}

khaoz_gpu_device_info device::describe() const {
    static_assert(sizeof(physical.properties.deviceName) == sizeof(khaoz_gpu_device_info::adapter_name));
    khaoz_gpu_device_info description{};
    std::memcpy(description.adapter_name, physical.properties.deviceName, sizeof(description.adapter_name));
    description.adapter_name[sizeof(description.adapter_name) - 1] = '\0';
    description.validation_armed = validation_.messenger != VK_NULL_HANDLE;
    description.validation_errors = validation_.errors.load(std::memory_order_relaxed);
    description.software_adapter = physical.llvmpipe;
    description.device_lost = lost_;
    return description;
}

void device::close() {
    if (!lost_ && handle != VK_NULL_HANDLE) {
        const VkResult result = api.vkDeviceWaitIdle(handle);
        if (result == VK_ERROR_DEVICE_LOST)
            lost_ = true;
        else
            check(result, "Could not drain the device for teardown");
    }
    pending_.clear();
}

device::~device() { release(); }

uint32_t device::release() noexcept {
    if (handle != VK_NULL_HANDLE) {
        if (!pending_.empty() && !lost_)
            api.vkDeviceWaitIdle(handle);
        pending_.clear();
        if (allocator != nullptr)
            vmaDestroyAllocator(allocator);
        if (timeline_ != VK_NULL_HANDLE)
            api.vkDestroySemaphore(handle, timeline_, nullptr);
        api.vkDestroyDevice(handle, nullptr);
        handle = VK_NULL_HANDLE;
    }
    if (validation_.messenger != VK_NULL_HANDLE) {
        instance_api_.vkDestroyDebugUtilsMessengerEXT(instance_, validation_.messenger, nullptr);
        validation_.messenger = VK_NULL_HANDLE;
    }
    if (instance_ != VK_NULL_HANDLE) {
        instance_api_.vkDestroyInstance(instance_, nullptr);
        instance_ = VK_NULL_HANDLE;
    }
    return validation_.errors.load(std::memory_order_relaxed);
}

} // namespace khaoz::vulkan
