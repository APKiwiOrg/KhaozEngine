#define VK_NO_PROTOTYPES
#include <vulkan/vulkan.h>

#include <atomic>
#include <bit>
#include <cinttypes>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <filesystem>
#include <mutex>
#include <string>
#include <type_traits>
#include <unordered_set>
#include <utility>
#include <vector>

#if defined(_WIN32)
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#else
#include <dlfcn.h>
#include <unistd.h>
#endif

namespace {
thread_local int purpose;
thread_local int mode;
thread_local int64_t session;
thread_local uint32_t invalid_device_lookups;
thread_local bool refuse_instance_creation;
std::mutex devices_mutex;
std::unordered_set<VkDevice> live_devices;
std::atomic_uint64_t next_teardown{1};

#if defined(_WIN32)
std::wstring environment_path(const wchar_t* name) {
    const auto size = GetEnvironmentVariableW(name, nullptr, 0);
    if (size == 0) return {};
    std::wstring path(size, L'\0');
    const auto length = GetEnvironmentVariableW(name, path.data(), size);
    if (length == 0 || length >= size) return {};
    path.resize(length);
    return path;
}
#endif

template<class T> uintptr_t id(T handle) {
    if constexpr (std::is_pointer_v<T>) return reinterpret_cast<uintptr_t>(handle);
    else return static_cast<uintptr_t>(handle);
}

auto system_library() {
    static const auto library = [] {
#if defined(_WIN32)
        const auto path = environment_path(L"KE_VULKAN_SUITE_SYSTEM_LOADER");
        return path.empty() ? nullptr : LoadLibraryW(path.c_str());
#else
        const char* path = std::getenv("KE_VULKAN_SUITE_SYSTEM_LOADER");
        return path == nullptr ? nullptr : dlopen(path, RTLD_NOW | RTLD_LOCAL);
#endif
    }();
    return library;
}

template<class T> T system_symbol(const char* name) {
    auto* library = system_library();
#if defined(_WIN32)
    return library == nullptr ? nullptr : std::bit_cast<T>(GetProcAddress(library, name));
#else
    return library == nullptr ? nullptr : std::bit_cast<T>(dlsym(library, name));
#endif
}

FILE* receipt() {
#if defined(_WIN32)
    const auto path = environment_path(L"KE_VULKAN_SUITE_EVIDENCE");
    if (path.empty()) return nullptr;
    const auto file = std::filesystem::path(path) / ("vulkan-" + std::to_string(GetCurrentProcessId()) + ".jsonl");
    FILE* log = nullptr;
    return _wfopen_s(&log, file.c_str(), L"a") == 0 ? log : nullptr;
#else
    const char* path = std::getenv("KE_VULKAN_SUITE_EVIDENCE");
    if (path == nullptr || *path == '\0') return nullptr;
    const auto file = std::filesystem::path(path) / ("vulkan-" + std::to_string(getpid()) + ".jsonl");
    return std::fopen(file.c_str(), "a");
#endif
}

void record_invalid_device_lookup(VkDevice device) {
    ++invalid_device_lookups;
    if (FILE* log = receipt()) {
        std::fprintf(log, "{\"kind\":\"invalid_device_lookup\",\"handle\":%" PRIuPTR "}\n", id(device));
        std::fclose(log);
    }
}

template<class T> T instance_symbol(VkInstance instance, const char* name) {
    const auto resolve = system_symbol<PFN_vkGetInstanceProcAddr>("vkGetInstanceProcAddr");
    return resolve == nullptr ? nullptr : std::bit_cast<T>(resolve(instance, name));
}

uint64_t begin_destroy(const char* kind, uintptr_t handle) {
    FILE* log = receipt();
    if (log == nullptr) return 0;
    const auto token = next_teardown.fetch_add(1, std::memory_order_relaxed);
    std::fprintf(log, "{\"kind\":\"%s\",\"handle\":%" PRIuPTR ",\"teardown\":%" PRIu64 "}\n",
                 kind, handle, token);
    std::fclose(log);
    return token;
}

void end_destroy(uint64_t token) {
    if (token == 0) return;
    if (FILE* log = receipt()) {
        std::fprintf(log, "{\"kind\":\"destroyed\",\"teardown\":%" PRIu64 "}\n", token);
        std::fclose(log);
    }
}

// 64 bit FNV-1a, http://www.isthe.com/chongo/tech/comp/fnv/. scripts/vulkan_hardware_run.py hashes the saved file alike.
uint64_t fnv1a(const void* data, size_t size) {
    uint64_t hash = 0xcbf29ce484222325;
    for (size_t index = 0; index < size; ++index)
        hash = (hash ^ static_cast<const unsigned char*>(data)[index]) * 0x100000001b3;
    return hash;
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

constexpr int support_probe = 1;

// The C++ backend asks for a driver with an instance of its own while it refuses a window.
bool probes_driver(const VkInstanceCreateInfo& info) {
    const auto* application = info.pApplicationInfo;
    return application != nullptr && application->pApplicationName != nullptr
        && std::strcmp(application->pApplicationName, "KhaozEngine driver probe") == 0;
}

void record_instance(VkInstance instance, const VkInstanceCreateInfo& info) {
    FILE* log = receipt();
    if (log == nullptr) return;
    const int intent = probes_driver(info) ? support_probe : purpose;
    bool validation = false;
    for (uint32_t index = 0; index < info.enabledLayerCount; ++index)
        validation |= std::strcmp(info.ppEnabledLayerNames[index], layer_name) == 0;
    bool sync = false;
    bool disabled = false;
    for (auto* next = static_cast<const VkBaseInStructure*>(info.pNext); next != nullptr; next = next->pNext) {
        if (next->sType != VK_STRUCTURE_TYPE_VALIDATION_FEATURES_EXT) continue;
        const auto& features = *reinterpret_cast<const VkValidationFeaturesEXT*>(next);
        disabled |= features.disabledValidationFeatureCount != 0;
        for (uint32_t index = 0; index < features.enabledValidationFeatureCount; ++index)
            sync |= features.pEnabledValidationFeatures[index] == VK_VALIDATION_FEATURE_ENABLE_SYNCHRONIZATION_VALIDATION_EXT;
    }
    const auto layer = validation ? layer_properties() : VkLayerProperties{};
    std::fprintf(log, "{\"kind\":\"instance\",\"instance\":%" PRIuPTR ",\"purpose\":%d,"
                     "\"layer\":%s,\"sync\":%s,\"disabled\":%s,\"layer_spec\":%u,\"layer_version\":%u}\n",
                 id(instance), intent, validation ? "true" : "false", sync ? "true" : "false",
                 disabled ? "true" : "false", layer.specVersion, layer.implementationVersion);
    std::fclose(log);
}

void record_refusal(VkResult result) {
    if (FILE* log = receipt()) {
        std::fprintf(log, "{\"kind\":\"instance_refused\",\"result\":%d}\n", static_cast<int>(result));
        std::fclose(log);
    }
}

std::string json_text(const char* text) {
    std::string value(text);
    for (char& letter : value)
        if (letter == '"' || letter == '\\' || static_cast<unsigned char>(letter) < 0x20) letter = '_';
    return value;
}

void record_driver(VkPhysicalDevice physical, VkDevice device) {
    FILE* log = receipt();
    if (log == nullptr) return;
    const auto describe = system_symbol<PFN_vkGetPhysicalDeviceProperties2>("vkGetPhysicalDeviceProperties2");
    VkPhysicalDeviceDriverProperties driver{};
    driver.sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_DRIVER_PROPERTIES;
    VkPhysicalDeviceProperties2 info{};
    info.sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PROPERTIES_2;
    info.pNext = &driver;
    if (describe != nullptr) describe(physical, &info);
    std::fprintf(log, "{\"kind\":\"device\",\"handle\":%" PRIuPTR ",\"physical\":%" PRIuPTR ",\"purpose\":%d,"
                     "\"session\":%" PRId64 ",\"vendor\":%u,\"device\":%u,\"driver_id\":%u,\"driver_version\":%u,"
                     "\"api_version\":%u,"
                     "\"color_samples\":%u,\"depth_samples\":%u,\"device_type\":%u,\"name\":\"%s\","
                     "\"driver_name\":\"%s\",\"driver_info\":\"%s\"}\n",
                 id(device), id(physical), purpose, session, info.properties.vendorID, info.properties.deviceID,
                 static_cast<unsigned>(driver.driverID), info.properties.driverVersion, info.properties.apiVersion,
                 info.properties.limits.framebufferColorSampleCounts, info.properties.limits.framebufferDepthSampleCounts,
                 static_cast<unsigned>(info.properties.deviceType), json_text(info.properties.deviceName).c_str(),
                 json_text(driver.driverName).c_str(), json_text(driver.driverInfo).c_str());
    std::fclose(log);
}
}

#if defined(_WIN32)
#define AUDIT_EXPORT extern "C" __declspec(dllexport) VKAPI_ATTR
#else
#define AUDIT_EXPORT extern "C" __attribute__((visibility("default"))) VKAPI_ATTR
#endif

#if defined(_WIN32)
AUDIT_EXPORT VkResult VKAPI_CALL vkEnumerateInstanceVersion(uint32_t* version) {
    const auto next = system_symbol<PFN_vkEnumerateInstanceVersion>("vkEnumerateInstanceVersion");
    return next == nullptr ? VK_ERROR_INITIALIZATION_FAILED : next(version);
}

AUDIT_EXPORT VkResult VKAPI_CALL vkEnumerateInstanceExtensionProperties(const char* layer, uint32_t* count,
                                                                        VkExtensionProperties* entries) {
    const auto next = system_symbol<PFN_vkEnumerateInstanceExtensionProperties>("vkEnumerateInstanceExtensionProperties");
    return next == nullptr ? VK_ERROR_INITIALIZATION_FAILED : next(layer, count, entries);
}

AUDIT_EXPORT VkResult VKAPI_CALL vkEnumerateInstanceLayerProperties(uint32_t* count, VkLayerProperties* entries) {
    const auto next = system_symbol<PFN_vkEnumerateInstanceLayerProperties>("vkEnumerateInstanceLayerProperties");
    return next == nullptr ? VK_ERROR_INITIALIZATION_FAILED : next(count, entries);
}
#endif

AUDIT_EXPORT void VKAPI_CALL ke_vulkan_audit_set_context(int intent, int pump_mode, int64_t pump_session) {
    purpose = intent;
    mode = pump_mode;
    session = pump_session;
}

AUDIT_EXPORT uint32_t VKAPI_CALL ke_vulkan_audit_invalid_device_lookups() {
    return invalid_device_lookups;
}

AUDIT_EXPORT void VKAPI_CALL ke_vulkan_audit_refuse_instance_creation(int refuse) {
    refuse_instance_creation = refuse != 0;
}

AUDIT_EXPORT VkResult VKAPI_CALL vkCreateInstance(const VkInstanceCreateInfo* info,
    const VkAllocationCallbacks* allocator, VkInstance* instance) {
    if (refuse_instance_creation) return VK_ERROR_INCOMPATIBLE_DRIVER;
    const auto next = system_symbol<PFN_vkCreateInstance>("vkCreateInstance");
    if (next == nullptr) return VK_ERROR_INITIALIZATION_FAILED;
    const auto result = next(info, allocator, instance);
    if (result == VK_SUCCESS) record_instance(*instance, *info);
    else record_refusal(result);
    return result;
}

AUDIT_EXPORT VkResult VKAPI_CALL vkCreateDevice(VkPhysicalDevice physical, const VkDeviceCreateInfo* info,
    const VkAllocationCallbacks* allocator, VkDevice* device) {
    const auto next = system_symbol<PFN_vkCreateDevice>("vkCreateDevice");
    if (next == nullptr) return VK_ERROR_INITIALIZATION_FAILED;
    const auto result = next(physical, info, allocator, device);
    if (result == VK_SUCCESS) {
        {
            const std::lock_guard lock(devices_mutex);
            live_devices.insert(*device);
        }
        record_driver(physical, *device);
    }
    return result;
}

AUDIT_EXPORT VkResult VKAPI_CALL vkEnumeratePhysicalDevices(VkInstance instance, uint32_t* count,
    VkPhysicalDevice* physical) {
    const auto next = system_symbol<PFN_vkEnumeratePhysicalDevices>("vkEnumeratePhysicalDevices");
    if (next == nullptr) return VK_ERROR_INITIALIZATION_FAILED;
    const auto result = next(instance, count, physical);
    if (physical != nullptr && (result == VK_SUCCESS || result == VK_INCOMPLETE)) {
        if (FILE* log = receipt()) {
            for (uint32_t index = 0; index < *count; ++index)
                std::fprintf(log, "{\"kind\":\"physical\",\"instance\":%" PRIuPTR ",\"physical\":%" PRIuPTR "}\n",
                             id(instance), id(physical[index]));
            std::fclose(log);
        }
    }
    return result;
}

AUDIT_EXPORT VkResult VKAPI_CALL vkCreateDebugUtilsMessengerEXT(VkInstance instance,
    const VkDebugUtilsMessengerCreateInfoEXT* info, const VkAllocationCallbacks* allocator,
    VkDebugUtilsMessengerEXT* messenger) {
    const auto next = instance_symbol<PFN_vkCreateDebugUtilsMessengerEXT>(instance, "vkCreateDebugUtilsMessengerEXT");
    if (next == nullptr) return VK_ERROR_EXTENSION_NOT_PRESENT;
    const auto result = next(instance, info, allocator, messenger);
    if (result == VK_SUCCESS) {
        if (FILE* log = receipt()) {
            std::fprintf(log, "{\"kind\":\"messenger\",\"instance\":%" PRIuPTR ",\"handle\":%" PRIuPTR
                         ",\"mode\":%d,\"session\":%" PRId64 ",\"message_severity\":%u,\"message_types\":%u}\n",
                         id(instance), id(*messenger), mode, session, info->messageSeverity, info->messageType);
            std::fclose(log);
        }
    }
    return result;
}

AUDIT_EXPORT void VKAPI_CALL vkDestroyDebugUtilsMessengerEXT(VkInstance instance, VkDebugUtilsMessengerEXT messenger,
    const VkAllocationCallbacks* allocator) {
    const auto next = instance_symbol<PFN_vkDestroyDebugUtilsMessengerEXT>(instance, "vkDestroyDebugUtilsMessengerEXT");
    if (next == nullptr) return;
    const auto token = begin_destroy("destroy_messenger", id(messenger));
    next(instance, messenger, allocator);
    end_destroy(token);
}

AUDIT_EXPORT void VKAPI_CALL vkDestroyDevice(VkDevice device, const VkAllocationCallbacks* allocator) {
    const auto next = system_symbol<PFN_vkDestroyDevice>("vkDestroyDevice");
    if (next == nullptr) return;
    {
        const std::lock_guard lock(devices_mutex);
        live_devices.erase(device);
    }
    const auto token = begin_destroy("destroy_device", id(device));
    next(device, allocator);
    end_destroy(token);
}

AUDIT_EXPORT void VKAPI_CALL vkDestroyInstance(VkInstance instance, const VkAllocationCallbacks* allocator) {
    const auto next = system_symbol<PFN_vkDestroyInstance>("vkDestroyInstance");
    if (next == nullptr) return;
    const auto token = begin_destroy("destroy_instance", id(instance));
    next(instance, allocator);
    end_destroy(token);
}

AUDIT_EXPORT VkResult VKAPI_CALL vkCreatePipelineCache(VkDevice device, const VkPipelineCacheCreateInfo* info,
    const VkAllocationCallbacks* allocator, VkPipelineCache* cache) {
    const auto next = system_symbol<PFN_vkCreatePipelineCache>("vkCreatePipelineCache");
    if (next == nullptr) return VK_ERROR_INITIALIZATION_FAILED;
    const auto result = next(device, info, allocator, cache);
    if (FILE* log = receipt()) {
        std::fprintf(log, "{\"kind\":\"pipeline_cache\",\"seed\":%" PRIu64 ",\"hash\":\"%016" PRIx64 "\",\"result\":%d}\n",
                     static_cast<uint64_t>(info->initialDataSize), fnv1a(info->pInitialData, info->initialDataSize),
                     static_cast<int>(result));
        std::fclose(log);
    }
    return result;
}

AUDIT_EXPORT PFN_vkVoidFunction VKAPI_CALL vkGetDeviceProcAddr(VkDevice device, const char* name) {
    const std::lock_guard lock(devices_mutex);
    if (!live_devices.contains(device)) {
        record_invalid_device_lookup(device);
        return nullptr;
    }
    const auto next = system_symbol<PFN_vkGetDeviceProcAddr>("vkGetDeviceProcAddr");
    if (next == nullptr) return nullptr;
    const auto address = next(device, name);
    if (address != nullptr && std::strcmp(name, "vkDestroyDevice") == 0)
        return std::bit_cast<PFN_vkVoidFunction>(&vkDestroyDevice);
    if (address != nullptr && std::strcmp(name, "vkCreatePipelineCache") == 0)
        return std::bit_cast<PFN_vkVoidFunction>(&vkCreatePipelineCache);
    return address;
}

AUDIT_EXPORT PFN_vkVoidFunction VKAPI_CALL vkGetInstanceProcAddr(VkInstance instance, const char* name) {
    const auto next = system_symbol<PFN_vkGetInstanceProcAddr>("vkGetInstanceProcAddr");
    if (next == nullptr) return nullptr;
    const auto address = next(instance, name);
    if (address == nullptr) return nullptr;
    const auto audited = {
        std::pair{"vkCreateInstance", std::bit_cast<PFN_vkVoidFunction>(&vkCreateInstance)},
        std::pair{"vkDestroyInstance", std::bit_cast<PFN_vkVoidFunction>(&vkDestroyInstance)},
        std::pair{"vkEnumeratePhysicalDevices", std::bit_cast<PFN_vkVoidFunction>(&vkEnumeratePhysicalDevices)},
        std::pair{"vkCreateDevice", std::bit_cast<PFN_vkVoidFunction>(&vkCreateDevice)},
        std::pair{"vkDestroyDevice", std::bit_cast<PFN_vkVoidFunction>(&vkDestroyDevice)},
        std::pair{"vkCreateDebugUtilsMessengerEXT", std::bit_cast<PFN_vkVoidFunction>(&vkCreateDebugUtilsMessengerEXT)},
        std::pair{"vkDestroyDebugUtilsMessengerEXT", std::bit_cast<PFN_vkVoidFunction>(&vkDestroyDebugUtilsMessengerEXT)},
        std::pair{"vkGetDeviceProcAddr", std::bit_cast<PFN_vkVoidFunction>(&vkGetDeviceProcAddr)},
        std::pair{"vkGetInstanceProcAddr", std::bit_cast<PFN_vkVoidFunction>(&vkGetInstanceProcAddr)},
    };
    for (const auto& [symbol, wrapper] : audited)
        if (std::strcmp(name, symbol) == 0) return wrapper;
    return address;
}
