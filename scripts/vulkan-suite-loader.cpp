#define VK_NO_PROTOTYPES
#include <vulkan/vulkan.h>

#include <array>
#include <bit>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <dlfcn.h>
#include <limits.h>
#include <unistd.h>
#include <vector>

namespace {
void* system_library() {
    static void* library = [] {
        const char* path = std::getenv("KE_VULKAN_SUITE_SYSTEM_LOADER");
        return path == nullptr ? nullptr : dlopen(path, RTLD_NOW | RTLD_LOCAL);
    }();
    return library;
}

template<class T> T system_symbol(const char* name) {
    auto* library = system_library();
    return library == nullptr ? nullptr : std::bit_cast<T>(dlsym(library, name));
}

FILE* receipt() {
    const char* path = std::getenv("KE_VULKAN_SUITE_EVIDENCE");
    if (path == nullptr) return nullptr;
    std::array<char, PATH_MAX> file{};
    const int len = std::snprintf(file.data(), file.size(), "%s/vulkan-%ld.jsonl", path,
                                  static_cast<long>(getpid()));
    if (len < 0 || static_cast<size_t>(len) >= file.size()) return nullptr;
    return std::fopen(file.data(), "a");
}

constexpr char layer_name[] = "VK_LAYER_KHRONOS_validation";

VkLayerProperties layer_properties() {
    const auto enumerate = system_symbol<PFN_vkEnumerateInstanceLayerProperties>("vkEnumerateInstanceLayerProperties");
    uint32_t count{};
    if (enumerate == nullptr || enumerate(&count, nullptr) != VK_SUCCESS) return {};
    std::vector<VkLayerProperties> layers(count);
    if (enumerate(&count, layers.data()) != VK_SUCCESS) return {};
    for (const auto& layer : layers)
        if (std::strcmp(layer.layerName, layer_name) == 0) return layer;
    return {};
}

void record_instance(const VkInstanceCreateInfo& info) {
    FILE* log = receipt();
    if (log == nullptr) return;
    bool validation = false;
    for (uint32_t index = 0; index < info.enabledLayerCount; ++index)
        validation |= std::strcmp(info.ppEnabledLayerNames[index], layer_name) == 0;
    bool sync = false;
    for (auto* next = static_cast<const VkBaseInStructure*>(info.pNext); next != nullptr; next = next->pNext) {
        if (next->sType != VK_STRUCTURE_TYPE_VALIDATION_FEATURES_EXT) continue;
        const auto& features = *reinterpret_cast<const VkValidationFeaturesEXT*>(next);
        for (uint32_t index = 0; index < features.enabledValidationFeatureCount; ++index)
            sync |= features.pEnabledValidationFeatures[index] == VK_VALIDATION_FEATURE_ENABLE_SYNCHRONIZATION_VALIDATION_EXT;
    }
    const auto layer = validation ? layer_properties() : VkLayerProperties{};
    std::fprintf(log, "{\"kind\":\"instance\",\"layer\":%s,\"sync\":%s,\"layer_spec\":%u,\"layer_version\":%u}\n",
                 validation ? "true" : "false", sync ? "true" : "false", layer.specVersion, layer.implementationVersion);
    std::fclose(log);
}

void record_driver(VkPhysicalDevice physical) {
    FILE* log = receipt();
    if (log == nullptr) return;
    const auto describe = system_symbol<PFN_vkGetPhysicalDeviceProperties2>("vkGetPhysicalDeviceProperties2");
    if (describe != nullptr) {
        VkPhysicalDeviceDriverProperties driver{};
        driver.sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_DRIVER_PROPERTIES;
        VkPhysicalDeviceProperties2 info{};
        info.sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PROPERTIES_2;
        info.pNext = &driver;
        describe(physical, &info);
        std::fprintf(log, "{\"kind\":\"device\",\"vendor\":%u,\"device\":%u,\"driver_id\":%u,"
                     "\"driver_version\":%u,\"api_version\":%u,\"color_samples\":%u,\"depth_samples\":%u}\n",
                     info.properties.vendorID, info.properties.deviceID, static_cast<unsigned>(driver.driverID),
                     info.properties.driverVersion, info.properties.apiVersion,
                     info.properties.limits.framebufferColorSampleCounts, info.properties.limits.framebufferDepthSampleCounts);
    }
    std::fclose(log);
}
}

#define AUDIT_EXPORT extern "C" __attribute__((visibility("default"))) VKAPI_ATTR

AUDIT_EXPORT VkResult VKAPI_CALL vkCreateInstance(const VkInstanceCreateInfo* info,
    const VkAllocationCallbacks* allocator, VkInstance* instance) {
    const auto next = system_symbol<PFN_vkCreateInstance>("vkCreateInstance");
    if (next == nullptr) return VK_ERROR_INITIALIZATION_FAILED;
    const auto result = next(info, allocator, instance);
    if (result == VK_SUCCESS) record_instance(*info);
    return result;
}

AUDIT_EXPORT VkResult VKAPI_CALL vkCreateDevice(VkPhysicalDevice physical, const VkDeviceCreateInfo* info,
    const VkAllocationCallbacks* allocator, VkDevice* device) {
    const auto next = system_symbol<PFN_vkCreateDevice>("vkCreateDevice");
    if (next == nullptr) return VK_ERROR_INITIALIZATION_FAILED;
    const auto result = next(physical, info, allocator, device);
    if (result == VK_SUCCESS) record_driver(physical);
    return result;
}

AUDIT_EXPORT PFN_vkVoidFunction VKAPI_CALL vkGetDeviceProcAddr(VkDevice device, const char* name) {
    const auto next = system_symbol<PFN_vkGetDeviceProcAddr>("vkGetDeviceProcAddr");
    return next == nullptr ? nullptr : next(device, name);
}

AUDIT_EXPORT PFN_vkVoidFunction VKAPI_CALL vkGetInstanceProcAddr(VkInstance instance, const char* name) {
    const auto next = system_symbol<PFN_vkGetInstanceProcAddr>("vkGetInstanceProcAddr");
    if (next == nullptr) return nullptr;
    const auto address = next(instance, name);
    if (address == nullptr) return nullptr;
    if (std::strcmp(name, "vkCreateInstance") == 0) return std::bit_cast<PFN_vkVoidFunction>(&vkCreateInstance);
    if (std::strcmp(name, "vkCreateDevice") == 0) return std::bit_cast<PFN_vkVoidFunction>(&vkCreateDevice);
    if (std::strcmp(name, "vkGetInstanceProcAddr") == 0) return std::bit_cast<PFN_vkVoidFunction>(&vkGetInstanceProcAddr);
    return address;
}
