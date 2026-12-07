#include "probe.hpp"

#include <algorithm>
#include <atomic>
#include <bit>
#include <iomanip>
#include <iostream>
#include <limits>

namespace {
constexpr auto validation_layer = "VK_LAYER_KHRONOS_validation";
constexpr auto validation_witness = "khaoz-window-system-probe";

struct validation {
    std::atomic_uint warnings{};
    std::atomic_uint errors{};
    std::atomic_bool observed{};
};

VKAPI_ATTR VkBool32 VKAPI_CALL receive(VkDebugUtilsMessageSeverityFlagBitsEXT severity, VkDebugUtilsMessageTypeFlagsEXT,
                                       const VkDebugUtilsMessengerCallbackDataEXT* data, void* context) {
    auto& sink = *static_cast<validation*>(context);
    if (data->pMessageIdName != nullptr && std::string_view(data->pMessageIdName) == validation_witness)
        sink.observed = true;
    if (severity == VK_DEBUG_UTILS_MESSAGE_SEVERITY_ERROR_BIT_EXT)
        ++sink.errors;
    if (severity == VK_DEBUG_UTILS_MESSAGE_SEVERITY_WARNING_BIT_EXT)
        ++sink.warnings;
    if (severity >= VK_DEBUG_UTILS_MESSAGE_SEVERITY_WARNING_BIT_EXT)
        std::cerr << "validation: " << data->pMessage << '\n';
    return VK_FALSE;
}

struct instance_resources {
    VkInstance instance{};
    VkDebugUtilsMessengerEXT messenger{};
    VkSurfaceKHR surface{};

    ~instance_resources() {
        if (surface != VK_NULL_HANDLE)
            vkDestroySurfaceKHR(instance, surface, nullptr);
        if (messenger != VK_NULL_HANDLE) {
            const auto destroy = std::bit_cast<PFN_vkDestroyDebugUtilsMessengerEXT>(
                vkGetInstanceProcAddr(instance, "vkDestroyDebugUtilsMessengerEXT"));
            destroy(instance, messenger, nullptr);
        }
        if (instance != VK_NULL_HANDLE)
            vkDestroyInstance(instance, nullptr);
    }
};

std::vector<const char*> instance_extensions(const window& wnd, completion_options& completion) {
    const auto properties = enumerate<VkExtensionProperties>(
        [](uint32_t* count, VkExtensionProperties* values) {
            return vkEnumerateInstanceExtensionProperties(nullptr, count, values);
        },
        "vkEnumerateInstanceExtensionProperties");
    std::vector extensions{VK_KHR_SURFACE_EXTENSION_NAME, wnd.extension(), VK_EXT_DEBUG_UTILS_EXTENSION_NAME};
    for (const auto* name : extensions)
        require(has_extension(properties, name), name);
    if (has_extension(properties, VK_KHR_GET_SURFACE_CAPABILITIES_2_EXTENSION_NAME)) {
        extensions.push_back(VK_KHR_GET_SURFACE_CAPABILITIES_2_EXTENSION_NAME);
        completion.khr_surface_maintenance = has_extension(properties, VK_KHR_SURFACE_MAINTENANCE_1_EXTENSION_NAME);
        completion.ext_surface_maintenance = has_extension(properties, VK_EXT_SURFACE_MAINTENANCE_1_EXTENSION_NAME);
        if (completion.khr_surface_maintenance)
            extensions.push_back(VK_KHR_SURFACE_MAINTENANCE_1_EXTENSION_NAME);
        if (completion.ext_surface_maintenance)
            extensions.push_back(VK_EXT_SURFACE_MAINTENANCE_1_EXTENSION_NAME);
    }
    return extensions;
}

void open_instance(instance_resources& state, validation& sink, const std::vector<const char*>& extensions) {
    const auto layers =
        enumerate<VkLayerProperties>(vkEnumerateInstanceLayerProperties, "vkEnumerateInstanceLayerProperties");
    require(std::ranges::any_of(
                layers, [](const auto& layer) { return std::string_view(layer.layerName) == validation_layer; }),
            "VK_LAYER_KHRONOS_validation is unavailable");
    auto app = vk_record<VkApplicationInfo>(VK_STRUCTURE_TYPE_APPLICATION_INFO);
    app.pApplicationName = validation_witness;
    app.apiVersion = VK_API_VERSION_1_3;
    auto debug = vk_record<VkDebugUtilsMessengerCreateInfoEXT>(VK_STRUCTURE_TYPE_DEBUG_UTILS_MESSENGER_CREATE_INFO_EXT);
    debug.messageSeverity = VK_DEBUG_UTILS_MESSAGE_SEVERITY_INFO_BIT_EXT |
                            VK_DEBUG_UTILS_MESSAGE_SEVERITY_WARNING_BIT_EXT |
                            VK_DEBUG_UTILS_MESSAGE_SEVERITY_ERROR_BIT_EXT;
    debug.messageType = VK_DEBUG_UTILS_MESSAGE_TYPE_GENERAL_BIT_EXT | VK_DEBUG_UTILS_MESSAGE_TYPE_VALIDATION_BIT_EXT |
                        VK_DEBUG_UTILS_MESSAGE_TYPE_PERFORMANCE_BIT_EXT;
    debug.pfnUserCallback = receive;
    debug.pUserData = &sink;
    auto create = vk_record<VkInstanceCreateInfo>(VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO);
    create.pNext = &debug;
    create.pApplicationInfo = &app;
    create.enabledLayerCount = 1;
    create.ppEnabledLayerNames = &validation_layer;
    create.enabledExtensionCount = static_cast<uint32_t>(extensions.size());
    create.ppEnabledExtensionNames = extensions.data();
    check(vkCreateInstance(&create, nullptr, &state.instance), "vkCreateInstance");
    const auto arm = std::bit_cast<PFN_vkCreateDebugUtilsMessengerEXT>(
        vkGetInstanceProcAddr(state.instance, "vkCreateDebugUtilsMessengerEXT"));
    const auto submit = std::bit_cast<PFN_vkSubmitDebugUtilsMessageEXT>(
        vkGetInstanceProcAddr(state.instance, "vkSubmitDebugUtilsMessageEXT"));
    require(arm != nullptr && submit != nullptr &&
                vkGetInstanceProcAddr(state.instance, "vkDestroyDebugUtilsMessengerEXT") != nullptr,
            "Debug utils entry points are unavailable");
    check(arm(state.instance, &debug, nullptr, &state.messenger), "vkCreateDebugUtilsMessengerEXT");
    auto witness =
        vk_record<VkDebugUtilsMessengerCallbackDataEXT>(VK_STRUCTURE_TYPE_DEBUG_UTILS_MESSENGER_CALLBACK_DATA_EXT);
    witness.pMessageIdName = validation_witness;
    witness.pMessage = "Window-system probe validation sink witness";
    submit(state.instance, VK_DEBUG_UTILS_MESSAGE_SEVERITY_INFO_BIT_EXT, VK_DEBUG_UTILS_MESSAGE_TYPE_GENERAL_BIT_EXT,
           &witness);
    require(sink.observed, "Debug utils did not deliver the sink witness");
    std::cout << "validation-layer=" << validation_layer << " sink=observed" << std::endl;
}

bool device_floor(VkPhysicalDevice adapter) {
    auto v13 = vk_record<VkPhysicalDeviceVulkan13Features>(VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_3_FEATURES);
    auto v12 = vk_record<VkPhysicalDeviceVulkan12Features>(VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_2_FEATURES);
    auto features = vk_record<VkPhysicalDeviceFeatures2>(VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_FEATURES_2);
    features.pNext = &v12;
    v12.pNext = &v13;
    vkGetPhysicalDeviceFeatures2(adapter, &features);
    VkPhysicalDeviceMemoryProperties memory{};
    vkGetPhysicalDeviceMemoryProperties(adapter, &memory);
    auto* end = memory.memoryTypes + memory.memoryTypeCount;
    const bool coherent_memory = std::any_of(memory.memoryTypes, end, [](const auto& type) {
        constexpr VkMemoryPropertyFlags coherent =
            VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT | VK_MEMORY_PROPERTY_HOST_COHERENT_BIT;
        return (type.propertyFlags & coherent) == coherent;
    });
    return v13.dynamicRendering && v13.synchronization2 && v12.timelineSemaphore && coherent_memory;
}

bool find_queues(VkPhysicalDevice adapter, VkSurfaceKHR surface, device_profile& profile) {
    uint32_t count{};
    vkGetPhysicalDeviceQueueFamilyProperties(adapter, &count, nullptr);
    std::vector<VkQueueFamilyProperties> families(count);
    vkGetPhysicalDeviceQueueFamilyProperties(adapter, &count, families.data());
    constexpr auto missing = std::numeric_limits<uint32_t>::max();
    device_profile pair{adapter, missing, missing};
    for (uint32_t i = 0; i < count; ++i) {
        VkBool32 present{};
        check(vkGetPhysicalDeviceSurfaceSupportKHR(adapter, i, surface, &present),
              "vkGetPhysicalDeviceSurfaceSupportKHR");
        const bool graphics = (families[i].queueFlags & VK_QUEUE_GRAPHICS_BIT) != 0;
        if (graphics && present) {
            profile = {adapter, i, i};
            return true;
        }
        if (graphics && pair.graphics_family == missing)
            pair.graphics_family = i;
        if (present && pair.present_family == missing)
            pair.present_family = i;
    }
    profile = pair;
    return pair.graphics_family != missing && pair.present_family != missing;
}

device_profile select_device(const instance_resources& state, VkDriverId expected) {
    const auto adapters = enumerate<VkPhysicalDevice>(
        [&](uint32_t* count, VkPhysicalDevice* values) {
            return vkEnumeratePhysicalDevices(state.instance, count, values);
        },
        "vkEnumeratePhysicalDevices");
    for (const auto adapter : adapters) {
        auto driver = vk_record<VkPhysicalDeviceDriverProperties>(VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_DRIVER_PROPERTIES);
        auto id = vk_record<VkPhysicalDeviceIDProperties>(VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_ID_PROPERTIES);
        auto properties = vk_record<VkPhysicalDeviceProperties2>(VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PROPERTIES_2);
        properties.pNext = &driver;
        driver.pNext = &id;
        vkGetPhysicalDeviceProperties2(adapter, &properties);
        std::cout << "adapter=" << properties.properties.deviceName << " api=" << properties.properties.apiVersion
                  << " driver-version=" << properties.properties.driverVersion << " driver=" << driver.driverName
                  << " driver-info=" << driver.driverInfo << " uuid=";
        for (const auto byte : id.deviceUUID)
            std::cout << std::hex << std::setw(2) << std::setfill('0') << static_cast<unsigned>(byte);
        std::cout << std::dec << std::endl;
        device_profile profile{};
        const bool supports_wsi = find_queues(adapter, state.surface, profile);
        const bool floor = properties.properties.apiVersion >= VK_API_VERSION_1_3 && device_floor(adapter) &&
                           properties.properties.limits.maxDescriptorSetUniformBuffersDynamic >= 8;
        std::cout << "surface-present-support=" << supports_wsi << " engine-feature-floor=" << floor << std::endl;
        if (driver.driverID == expected && floor && supports_wsi)
            return profile;
    }
    throw std::runtime_error(
        "The selected ICD has no adapter that meets the Vulkan 1.3 floor and has presenting queues");
}

void witness_loader(VkDriverId expected, validation& sink) {
    {
        instance_resources state;
        open_instance(state, sink, {VK_EXT_DEBUG_UTILS_EXTENSION_NAME});
        const auto adapters = enumerate<VkPhysicalDevice>(
            [&](uint32_t* count, VkPhysicalDevice* values) {
                return vkEnumeratePhysicalDevices(state.instance, count, values);
            },
            "vkEnumeratePhysicalDevices");
        require(!adapters.empty(), "The registered ICD published no adapters");
        for (auto adapter : adapters) {
            auto driver =
                vk_record<VkPhysicalDeviceDriverProperties>(VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_DRIVER_PROPERTIES);
            auto properties = vk_record<VkPhysicalDeviceProperties2>(VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PROPERTIES_2);
            properties.pNext = &driver;
            vkGetPhysicalDeviceProperties2(adapter, &properties);
            require(driver.driverID == expected, "The loader exposed an unexpected driver");
        }

        const auto physical = adapters.front();
        uint32_t count{};
        vkGetPhysicalDeviceQueueFamilyProperties(physical, &count, nullptr);
        std::vector<VkQueueFamilyProperties> families(count);
        vkGetPhysicalDeviceQueueFamilyProperties(physical, &count, families.data());
        families.resize(count);
        const auto family = std::ranges::find_if(families, [](const auto& queue) { return queue.queueCount != 0; });
        require(family != families.end(), "The registered ICD published no queues");
        const float priority = 1;
        auto queue = vk_record<VkDeviceQueueCreateInfo>(VK_STRUCTURE_TYPE_DEVICE_QUEUE_CREATE_INFO);
        queue.queueFamilyIndex = static_cast<uint32_t>(family - families.begin());
        queue.queueCount = 1;
        queue.pQueuePriorities = &priority;
        auto desc = vk_record<VkDeviceCreateInfo>(VK_STRUCTURE_TYPE_DEVICE_CREATE_INFO);
        desc.queueCreateInfoCount = 1;
        desc.pQueueCreateInfos = &queue;
        VkDevice device{};
        check(vkCreateDevice(physical, &desc, nullptr, &device), "vkCreateDevice for the loader witness");
        vkDestroyDevice(device, nullptr);
    }
    require(sink.errors == 0, "Vulkan validation reported loader witness errors");
    std::cout << "loader-witness=observed driver-id=" << expected << std::endl;
}

} // namespace

bool has_extension(const std::vector<VkExtensionProperties>& extensions, const char* name) {
    return std::ranges::any_of(
        extensions, [name](const auto& extension) { return std::string_view(extension.extensionName) == name; });
}

int main(int argc, char** argv) {
    const bool witness = argc == 3 && std::string_view(argv[1]) == "--loader-witness";
    const bool swiftshader = argc == 3 && std::string_view(argv[2]) == "swiftshader";
    const bool witness_lavapipe = witness && std::string_view(argv[2]) == "lavapipe";
    if (argc < 2 || argc > 3 || (argc == 3 && !swiftshader && !witness_lavapipe))
        return 2;
    const auto driver = swiftshader ? VK_DRIVER_ID_GOOGLE_SWIFTSHADER : VK_DRIVER_ID_MESA_LLVMPIPE;
    validation sink;
    try {
        if (witness) {
            witness_loader(driver, sink);
            return 0;
        }
        bool completed{};
        {
            const window wnd(argv[1]);
            instance_resources state;
            completion_options completion{};
            open_instance(state, sink, instance_extensions(wnd, completion));
            state.surface = wnd.surface(state.instance);
            std::cout << "surface=" << wnd.extension() << std::endl;
            const auto chosen = select_device(state, driver);
            std::cout << "graphics-family=" << chosen.graphics_family << " present-family=" << chosen.present_family
                      << std::endl;
            completed = present_frame(wnd, state.surface, chosen, completion);
        }
        std::cout << "validation-errors=" << sink.errors.load() << " validation-warnings=" << sink.warnings.load()
                  << std::endl;
        require(sink.errors == 0, "Vulkan validation reported errors");
        require(completed, "No matching presentation completion mechanism was observed");
        std::cout << "profile=observed" << std::endl;
        return 0;
    } catch (const std::exception& error) {
        std::cerr << (witness ? "loader-witness=unproven " : "profile=unqualified ") << error.what()
                  << " validation-errors=" << sink.errors.load() << std::endl;
        return 1;
    }
}
