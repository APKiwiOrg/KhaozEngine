#include "device.hpp"
#include "portability_subset.hpp"

#include <algorithm>
#include <cstring>
#include <string_view>

namespace khaoz::vulkan {
namespace {

bool contains(std::string_view text, std::string_view part) {
    const auto lower = [](char value) {
        return value >= 'A' && value <= 'Z' ? static_cast<char>(value + ('a' - 'A')) : value;
    };
    return part.empty() ||
           !std::ranges::search(text, part, [&](char left, char right) { return lower(left) == lower(right); }).empty();
}

const char* missing_requirement(const VolkInstanceTable& api, VkPhysicalDevice physical) {
    auto features13 = info<VkPhysicalDeviceVulkan13Features>(VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_3_FEATURES);
    auto features12 = info<VkPhysicalDeviceVulkan12Features>(VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_2_FEATURES);
    auto features = info<VkPhysicalDeviceFeatures2>(VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_FEATURES_2);
    features.pNext = &features12;
    features12.pNext = &features13;
    api.vkGetPhysicalDeviceFeatures2(physical, &features);
    if (!features12.timelineSemaphore)
        return "Timeline semaphores are required";
    if (!features13.synchronization2)
        return "Synchronization2 is required";
    if (!features13.dynamicRendering)
        return "Dynamic rendering is required";

    VkPhysicalDeviceMemoryProperties memory{};
    api.vkGetPhysicalDeviceMemoryProperties(physical, &memory);
    const auto types = std::span{memory.memoryTypes}.first(memory.memoryTypeCount);
    return std::ranges::any_of(types,
                               [](const auto& type) {
                                   return (type.propertyFlags & gpu::abi_u32(VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT)) != 0;
                               })
               ? nullptr
               : "Host-visible memory is required";
}

adapter inspect(const VolkInstanceTable& api, VkPhysicalDevice candidate, VkSurfaceKHR surface,
                present_fence_support completion) {
    adapter result{};
    result.handle = candidate;
    api.vkGetPhysicalDeviceProperties(candidate, &result.properties);
    if (result.properties.apiVersion < api_version) {
        result.rejection = "Vulkan 1.3 is required";
        return result;
    }

    VkPhysicalDeviceDriverProperties driver{
        .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_DRIVER_PROPERTIES,
        .pNext = nullptr,
        .driverID = VK_DRIVER_ID_MAX_ENUM,
        .driverName = {},
        .driverInfo = {},
        .conformanceVersion = {},
    };
    auto controls =
        info<VkPhysicalDeviceFloatControlsProperties>(VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_FLOAT_CONTROLS_PROPERTIES);
    driver.pNext = &controls;
    auto id = info<VkPhysicalDeviceIDProperties>(VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_ID_PROPERTIES);
    id.pNext = &driver;
    auto extended = info<VkPhysicalDeviceProperties2>(VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PROPERTIES_2);
    extended.pNext = &id;
    api.vkGetPhysicalDeviceProperties2(candidate, &extended);
    result.driver_id = driver.driverID;
    result.shader_float_controls = controls.shaderSignedZeroInfNanPreserveFloat32 != VK_FALSE;
    result.moltenvk = driver.driverID == VK_DRIVER_ID_MOLTENVK;
    result.llvmpipe =
        driver.driverID == VK_DRIVER_ID_MESA_LLVMPIPE || contains(result.properties.deviceName, "llvmpipe");
    std::ranges::copy(id.deviceUUID, result.persistent_id.begin());
    std::ranges::copy(id.driverUUID, result.driver_uuid.begin());
    result.rejection = missing_requirement(api, candidate);
    if (result.rejection != nullptr)
        return result;

    uint32_t count{};
    api.vkGetPhysicalDeviceQueueFamilyProperties(candidate, &count, nullptr);
    std::vector<VkQueueFamilyProperties> queues(count);
    api.vkGetPhysicalDeviceQueueFamilyProperties(candidate, &count, queues.data());
    queues.resize(count);
    const auto graphics = std::ranges::find_if(queues, [](const auto& family) {
        constexpr VkQueueFlags required = VK_QUEUE_GRAPHICS_BIT | VK_QUEUE_COMPUTE_BIT;
        return family.queueCount != 0 && (family.queueFlags & required) == required;
    });
    if (graphics == queues.end()) {
        result.rejection = "A queue supporting graphics and compute is required";
        return result;
    }
    result.queue_family = static_cast<uint32_t>(graphics - queues.begin());
    result.timestamp_valid_bits = graphics->timestampValidBits;

    std::vector<VkExtensionProperties> extensions;
    check(enumerate(extensions,
                    [&](auto* size, auto* entries) {
                        return api.vkEnumerateDeviceExtensionProperties(candidate, nullptr, size, entries);
                    }),
          {"vkEnumerateDeviceExtensionProperties", "Could not enumerate device extensions"});
    if (surface != VK_NULL_HANDLE) {
        result.presentation = inspect_surface(api, {candidate, surface, queues, extensions, completion});
        if (result.presentation->reason != KHAOZ_GPU_REASON_NONE) {
            result.rejection = surface_rejection(result.presentation->reason);
            return result;
        }
        result.queue_family = result.presentation->graphics_family;
        result.timestamp_valid_bits = queues.at(result.queue_family).timestampValidBits;
    }
    result.portability_subset = std::ranges::any_of(extensions, [](const auto& extension) {
        return std::strcmp(extension.extensionName, portability_subset_extension) == 0;
    });
    if (std::ranges::any_of(extensions, [](const auto& extension) {
            return std::strcmp(extension.extensionName, VK_KHR_PIPELINE_EXECUTABLE_PROPERTIES_EXTENSION_NAME) == 0;
        })) {
        auto executable = info<VkPhysicalDevicePipelineExecutablePropertiesFeaturesKHR>(
            VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PIPELINE_EXECUTABLE_PROPERTIES_FEATURES_KHR);
        auto features = info<VkPhysicalDeviceFeatures2>(VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_FEATURES_2);
        features.pNext = &executable;
        api.vkGetPhysicalDeviceFeatures2(candidate, &features);
        result.pipeline_statistics = executable.pipelineExecutableInfo != VK_FALSE;
    }
    if (result.portability_subset) {
        portability_subset_properties portability;
        extended.pNext = &portability;
        api.vkGetPhysicalDeviceProperties2(candidate, &extended);
        result.vertex_stride_alignment = std::max(portability.min_vertex_input_binding_stride_alignment, 1u);

        portability_subset_features portability_features;
        auto features = info<VkPhysicalDeviceFeatures2>(VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_FEATURES_2);
        features.pNext = &portability_features;
        api.vkGetPhysicalDeviceFeatures2(candidate, &features);
        result.portability_sampler_lod_bias = portability_features.samplerMipLodBias != VK_FALSE;
    }
    return result;
}

khaoz_gpu_adapter_class adapter_class(VkPhysicalDeviceType type) {
    switch (type) {
    case VK_PHYSICAL_DEVICE_TYPE_INTEGRATED_GPU:
        return KHAOZ_GPU_ADAPTER_INTEGRATED;
    case VK_PHYSICAL_DEVICE_TYPE_DISCRETE_GPU:
        return KHAOZ_GPU_ADAPTER_DISCRETE;
    case VK_PHYSICAL_DEVICE_TYPE_VIRTUAL_GPU:
        return KHAOZ_GPU_ADAPTER_VIRTUAL;
    case VK_PHYSICAL_DEVICE_TYPE_CPU:
        return KHAOZ_GPU_ADAPTER_CPU;
    default:
        return KHAOZ_GPU_ADAPTER_OTHER;
    }
}

bool adapter_matches(const adapter& candidate, std::string_view name) {
    return name == "llvmpipe" ? candidate.llvmpipe : contains(candidate.properties.deviceName, name);
}

khaoz_gpu_reason window_reason(const adapter& candidate) {
    return candidate.presentation ? candidate.presentation->reason : KHAOZ_GPU_REASON_NONE;
}

const adapter* choose(const khaoz_gpu_device_desc& request, std::span<const adapter> adapters) {
    if (request.select_adapter != nullptr) {
        std::vector<khaoz_gpu_adapter> choices;
        choices.reserve(adapters.size());
        for (const auto& adapter : adapters) {
            khaoz_gpu_adapter choice{};
            choice.name = adapter.properties.deviceName;
            choice.rejection = adapter.rejection;
            std::ranges::copy(adapter.persistent_id, choice.persistent_id);
            choice.adapter_class = gpu::abi_u32(adapter_class(adapter.properties.deviceType));
            choice.software_adapter = adapter.llvmpipe;
            choice.window_reason = gpu::abi_u32(window_reason(adapter));
            choice.api_version = adapter.properties.apiVersion;
            choices.push_back(choice);
        }
        const auto picked =
            request.select_adapter(choices.data(), static_cast<uint32_t>(choices.size()), request.selection_context);
        if (picked < 0 || static_cast<size_t>(picked) >= adapters.size())
            return nullptr;
        return &adapters[static_cast<size_t>(picked)];
    }

    const std::string_view name = request.adapter_name != nullptr ? request.adapter_name : "";
    const auto match = std::ranges::find_if(
        adapters, [&](const auto& adapter) { return adapter.rejection == nullptr && adapter_matches(adapter, name); });
    return match == adapters.end() ? nullptr : &*match;
}

void refuse_unselected_surface(const khaoz_gpu_device_desc& request, std::span<const adapter> candidates,
                               uint32_t kind) {
    const bool has_selector = request.select_adapter != nullptr;
    if (has_selector && std::ranges::any_of(candidates, [](const auto& entry) { return entry.rejection == nullptr; }))
        gpu::refuse_window(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_WINDOW_SELECTION_DECLINED,
                           "The adapter selector declined the window request", {.kind = kind});

    struct failure_flag {
        khaoz_gpu_reason reason;
        khaoz_gpu_window_adapter_failure flag;
    };
    constexpr std::array failures{
        failure_flag{KHAOZ_GPU_REASON_WINDOW_SWAPCHAIN_EXTENSION, KHAOZ_GPU_WINDOW_ADAPTER_SWAPCHAIN},
        failure_flag{KHAOZ_GPU_REASON_WINDOW_PRESENT_QUEUE, KHAOZ_GPU_WINDOW_ADAPTER_PRESENT_QUEUE},
        failure_flag{KHAOZ_GPU_REASON_WINDOW_SURFACE_PROFILE, KHAOZ_GPU_WINDOW_ADAPTER_SURFACE_PROFILE},
    };
    const std::string_view name = request.adapter_name != nullptr ? request.adapter_name : "";
    uint32_t causes{};
    for (const auto& candidate : candidates) {
        if (!has_selector && !adapter_matches(candidate, name))
            continue;
        const auto reason = window_reason(candidate);
        const auto failure = std::ranges::find(failures, reason, &failure_flag::reason);
        if (failure != failures.end())
            causes |= gpu::abi_u32(failure->flag);
    }
    if (causes == 0)
        return;
    for (const auto& failure : failures) {
        if (causes == gpu::abi_u32(failure.flag))
            gpu::refuse_window(KHAOZ_ERROR_UNSUPPORTED, failure.reason, surface_rejection(failure.reason),
                               {.kind = kind});
    }
    khaoz_gpu_refusal refusal{};
    refusal.reason = gpu::abi_u32(KHAOZ_GPU_REASON_WINDOW_ADAPTERS_REJECTED);
    refusal.actual_kind = kind;
    refusal.invalid_value = causes;
    throw gpu::refusal_error{KHAOZ_ERROR_UNSUPPORTED, refusal, "Adapters refused the surface for different reasons"};
}

} // namespace

VkResult enumerate_adapters(const VolkInstanceTable& api, VkInstance instance, uint32_t* count,
                            VkPhysicalDevice* devices) {
    const auto result = api.vkEnumeratePhysicalDevices(instance, count, devices);
    // The Khronos loader fails the count this way when its drivers report no device.
    if (devices != nullptr || result != VK_ERROR_INITIALIZATION_FAILED)
        return result;
    *count = 0;
    return VK_SUCCESS;
}

void refuse_no_devices() {
    gpu::refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_NO_DEVICES, "The loader found no GPU adapters");
}

void device::select_adapter(const khaoz_gpu_device_desc& request) {
    std::vector<VkPhysicalDevice> adapters;
    check(enumerate(
              adapters,
              [&](auto* count, auto* devices) { return enumerate_adapters(instance_api_, instance_, count, devices); }),
          {"vkEnumeratePhysicalDevices", "Could not enumerate GPU adapters"});
    if (adapters.empty())
        refuse_no_devices();

    std::vector<adapter> candidates;
    candidates.reserve(adapters.size());
    const auto surface = surface_ ? surface_->get() : VK_NULL_HANDLE;
    for (const auto candidate_handle : adapters)
        candidates.push_back(inspect(instance_api_, candidate_handle, surface, present_fences_));
    const auto* picked = choose(request, candidates);
    if (picked != nullptr && picked->rejection == nullptr) {
        physical = *picked;
        return;
    }
    if (surface != VK_NULL_HANDLE) {
        if (picked == nullptr)
            refuse_unselected_surface(request, candidates, window_kind_);
        else if (const auto reason = window_reason(*picked); reason != KHAOZ_GPU_REASON_NONE)
            gpu::refuse_window(KHAOZ_ERROR_UNSUPPORTED, reason, surface_rejection(reason), {.kind = window_kind_});
    }
    gpu::refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_ADAPTER, "No eligible GPU adapter matches the request");
}

} // namespace khaoz::vulkan
