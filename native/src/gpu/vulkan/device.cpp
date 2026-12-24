#include "device.hpp"
#include "portability_subset.hpp"

#include <algorithm>
#include <array>
#include <cstdio>
#include <cstring>
#include <limits>
#include <utility>

namespace khaoz::vulkan {
namespace {

using gpu::abi_u32;
using gpu::refuse;

// Volk's bootstrap entry points are global while its instance and device tables are populated.
std::mutex loader_setup;

void require_loader_entry_point(bool available, khaoz_gpu_loader_entry_point entry, const char* diagnostic) {
    if (available)
        return;
    khaoz_gpu_refusal details{};
    details.reason = gpu::abi_u32(KHAOZ_GPU_REASON_LOADER_ENTRY_POINT);
    details.invalid_value = gpu::abi_u32(entry);
    throw gpu::refusal_error{KHAOZ_ERROR_UNSUPPORTED, details, diagnostic};
}

void enumerate_portability(VkInstanceCreateInfo& desc, std::vector<const char*>& extensions,
                           std::span<const VkExtensionProperties> available) {
    if (!has_extension(available, VK_KHR_PORTABILITY_ENUMERATION_EXTENSION_NAME))
        return;
    extensions.push_back(VK_KHR_PORTABILITY_ENUMERATION_EXTENSION_NAME);
    desc.flags |= VK_INSTANCE_CREATE_ENUMERATE_PORTABILITY_BIT_KHR;
}

VkResult open_instance(VkInstanceCreateInfo desc, std::span<const char* const> extensions, const char* name,
                       VkInstance& instance) {
    auto application = info<VkApplicationInfo>(VK_STRUCTURE_TYPE_APPLICATION_INFO);
    application.pApplicationName = name;
    application.apiVersion = api_version;
    desc.pApplicationInfo = &application;
    desc.enabledExtensionCount = static_cast<uint32_t>(extensions.size());
    desc.ppEnabledExtensionNames = extensions.data();
    const VkResult created = vkCreateInstance(&desc, nullptr, &instance);
    if (created == VK_ERROR_INCOMPATIBLE_DRIVER) {
        gpu::refuse_driver(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_NO_DRIVER,
                           "No compatible Vulkan driver is available", created, "vkCreateInstance");
    }
    return created;
}

void require_driver(std::span<const VkExtensionProperties> available) {
    auto desc = info<VkInstanceCreateInfo>(VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO);
    std::vector<const char*> extensions;
    enumerate_portability(desc, extensions, available);
    VkInstance probe{};
    // scripts/vulkan-suite-loader.cpp files an instance of this name as a support probe.
    if (open_instance(desc, extensions, "KhaozEngine driver probe", probe) != VK_SUCCESS)
        return;
    VolkInstanceTable api{};
    volkLoadInstanceTable(&api, probe);
    uint32_t count{};
    const VkResult counted = enumerate_adapters(api, probe, &count, nullptr);
    api.vkDestroyInstance(probe, nullptr);
    if (counted == VK_SUCCESS && count == 0)
        refuse_no_devices();
}

} // namespace

void device::open(const khaoz_gpu_device_desc& desc, std::unique_ptr<gpu::window_lease> lease,
                  PFN_vkGetInstanceProcAddr injected_loader, bool enable_frames) {
    window_lease_ = std::move(lease);
    present_fences_.requested = enable_frames;
    window_extension_request wsi{};
    if (window_lease_ != nullptr) {
        const auto& host = window_lease_->host();
        window_kind_ = gpu::abi_u32(host.kind);
        window_owner_ = host.owner;
        wsi = {window_kind_, window_lease_->vulkan_extensions()};
    }

    auto path = loader_environment();
    get_instance_proc_ = injected_loader != nullptr ? injected_loader : module_.open(path ? path->c_str() : nullptr);
    if (get_instance_proc_ == nullptr) {
        if (!module_.loaded())
            refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_LOADER, "The system GPU loader is unavailable");
        require_loader_entry_point(false, KHAOZ_GPU_LOADER_ENTRY_POINT_GET_INSTANCE_PROC_ADDR,
                                   "The Vulkan loader does not expose vkGetInstanceProcAddr");
    }
    validation_.sink = desc.validation_sink;
    validation_.context = desc.validation_context;
    {
        std::lock_guard setup(loader_setup);
        volkInitializeCustom(get_instance_proc_);
        create_instance(desc.validation, wsi);
    }
    if (window_lease_ != nullptr) {
        const std::array queries{
            std::pair{"vkGetPhysicalDeviceSurfaceSupportKHR",
                      instance_api_.vkGetPhysicalDeviceSurfaceSupportKHR != nullptr},
            std::pair{"vkGetPhysicalDeviceSurfaceFormatsKHR",
                      instance_api_.vkGetPhysicalDeviceSurfaceFormatsKHR != nullptr},
            std::pair{"vkGetPhysicalDeviceSurfacePresentModesKHR",
                      instance_api_.vkGetPhysicalDeviceSurfacePresentModesKHR != nullptr},
        };
        for (const auto& [command, available] : queries) {
            if (!available)
                gpu::refuse_window(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_WINDOW_SURFACE_UNAVAILABLE,
                                   "The Vulkan driver lacks a window surface command", {.kind = window_kind_}, command);
        }
        surface_.emplace(*window_lease_, get_instance_proc_, instance_, nullptr);
    }
    select_adapter(desc);
    probe_attachment_formats();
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
    allocation.preferredLargeHeapBlockSize = memory_block_bytes;
    create_handle(allocator, [&](auto* out) { return vmaCreateAllocator(&allocation, out); },
                  {"vmaCreateAllocator", "Could not create the GPU allocator"});
}

void device::create_instance(uint32_t validation_mode, window_extension_request wsi) {
    const bool probing = validation_mode == gpu::abi_u32(KHAOZ_GPU_VALIDATION_PROBE);
    const bool enable_validation = !probing && validation_mode != gpu::abi_u32(KHAOZ_GPU_VALIDATION_OFF);
    if (vkEnumerateInstanceVersion == nullptr)
        refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_LOADER_VERSION_EXPORT,
               "The Vulkan 1.0 loader has no version export");
    uint32_t loader_version{};
    check(vkEnumerateInstanceVersion(&loader_version),
          {"vkEnumerateInstanceVersion", "Could not query the Vulkan loader version"});
    if (loader_version < api_version) {
        khaoz_gpu_refusal details{};
        details.reason = gpu::abi_u32(KHAOZ_GPU_REASON_LOADER_VERSION);
        details.invalid_value = loader_version;
        throw gpu::refusal_error{KHAOZ_ERROR_UNSUPPORTED, details, "The reported loader version is below Vulkan 1.3"};
    }
    require_loader_entry_point(vkCreateInstance != nullptr, KHAOZ_GPU_LOADER_ENTRY_POINT_CREATE_INSTANCE,
                               "The Vulkan loader does not expose vkCreateInstance");
    require_loader_entry_point(vkEnumerateInstanceExtensionProperties != nullptr,
                               KHAOZ_GPU_LOADER_ENTRY_POINT_ENUMERATE_INSTANCE_EXTENSIONS,
                               "The Vulkan loader does not expose vkEnumerateInstanceExtensionProperties");
    if (!probing) {
        require_loader_entry_point(vkEnumerateInstanceLayerProperties != nullptr,
                                   KHAOZ_GPU_LOADER_ENTRY_POINT_ENUMERATE_INSTANCE_LAYERS,
                                   "The Vulkan loader does not expose vkEnumerateInstanceLayerProperties");
    }

    std::vector<VkExtensionProperties> available;
    check(enumerate(available,
                    [](auto* count, auto* extensions) {
                        return vkEnumerateInstanceExtensionProperties(nullptr, count, extensions);
                    }),
          {"vkEnumerateInstanceExtensionProperties", "Could not enumerate instance extensions"});

    // The drivers bring the window extensions, so a loader without a driver lists none of them.
    if (!std::ranges::all_of(wsi.required, [&](const char* name) { return has_extension(available, name); }))
        require_driver(available);
    auto extensions = window_instance_extensions(wsi, available);
    if (present_fences_.requested && has_extension(available, VK_KHR_GET_SURFACE_CAPABILITIES_2_EXTENSION_NAME)) {
        present_fences_.khr = has_extension(available, VK_KHR_SURFACE_MAINTENANCE_1_EXTENSION_NAME);
        present_fences_.ext = has_extension(available, VK_EXT_SURFACE_MAINTENANCE_1_EXTENSION_NAME);
        if (present_fences_.khr || present_fences_.ext)
            extensions.push_back(VK_KHR_GET_SURFACE_CAPABILITIES_2_EXTENSION_NAME);
        if (present_fences_.khr)
            extensions.push_back(VK_KHR_SURFACE_MAINTENANCE_1_EXTENSION_NAME);
        if (present_fences_.ext)
            extensions.push_back(VK_EXT_SURFACE_MAINTENANCE_1_EXTENSION_NAME);
    }
    auto desc = info<VkInstanceCreateInfo>(VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO);
    enumerate_portability(desc, extensions, available);

    auto debug = validation_.create_info();
    const VkValidationFeatureEnableEXT sync = VK_VALIDATION_FEATURE_ENABLE_SYNCHRONIZATION_VALIDATION_EXT;
    auto features = info<VkValidationFeaturesEXT>(VK_STRUCTURE_TYPE_VALIDATION_FEATURES_EXT);
    if (enable_validation) {
        std::vector<VkLayerProperties> layers;
        check(enumerate(layers, vkEnumerateInstanceLayerProperties),
              {"vkEnumerateInstanceLayerProperties", "Could not enumerate validation layers"});
        const bool found = std::ranges::any_of(
            layers, [](const auto& layer) { return std::strcmp(layer.layerName, validation_layer) == 0; });
        if (!found)
            refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_VALIDATION_LAYER_MISSING,
                   "The Khronos validation layer is not installed");
        if (!has_extension(available, VK_EXT_DEBUG_UTILS_EXTENSION_NAME))
            refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_VALIDATION,
                   "The loader does not provide the validation messenger extension");
        extensions.push_back(VK_EXT_DEBUG_UTILS_EXTENSION_NAME);
        desc.enabledLayerCount = 1;
        desc.ppEnabledLayerNames = &validation_layer;
        desc.pNext = &debug;
        if (validation_mode == gpu::abi_u32(KHAOZ_GPU_VALIDATION_SYNC)) {
            std::vector<VkExtensionProperties> layer_extensions;
            check(enumerate(layer_extensions,
                            [](auto* count, auto* entries) {
                                return vkEnumerateInstanceExtensionProperties(validation_layer, count, entries);
                            }),
                  {"vkEnumerateInstanceExtensionProperties", "Could not enumerate validation-layer extensions"});
            if (!has_extension(layer_extensions, VK_EXT_VALIDATION_FEATURES_EXTENSION_NAME))
                refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_VALIDATION,
                       "The validation layer does not provide synchronization validation");
            extensions.push_back(VK_EXT_VALIDATION_FEATURES_EXTENSION_NAME);
            features.enabledValidationFeatureCount = 1;
            features.pEnabledValidationFeatures = &sync;
            features.pNext = &debug;
            desc.pNext = &features;
        }
    }

    VkInstance candidate{};
    const VkResult created = open_instance(desc, extensions, "KhaozEngine", candidate);
    if (created == VK_ERROR_LAYER_NOT_PRESENT && enable_validation) {
        gpu::refuse_driver(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_VALIDATION,
                           "The requested validation layer could not load", created, "vkCreateInstance");
    }
    check(created, {"vkCreateInstance", "Could not create the GPU instance"});
    instance_ = candidate;
    instance_api_version_ = api_version;
    constexpr std::array wsi_features{
        std::pair{VK_KHR_SURFACE_EXTENSION_NAME, KHAOZ_GPU_WINDOW_INSTANCE_SURFACE},
        std::pair{"VK_KHR_win32_surface", KHAOZ_GPU_WINDOW_INSTANCE_WIN32},
        std::pair{"VK_KHR_xlib_surface", KHAOZ_GPU_WINDOW_INSTANCE_XLIB},
        std::pair{"VK_KHR_wayland_surface", KHAOZ_GPU_WINDOW_INSTANCE_WAYLAND},
    };
    for (const auto& [name, bit] : wsi_features) {
        if (std::ranges::any_of(extensions,
                                [name](const char* extension) { return std::strcmp(name, extension) == 0; }))
            instance_features_ |= abi_u32(bit);
    }
    if (features.enabledValidationFeatureCount != 0)
        instance_features_ |= abi_u32(KHAOZ_GPU_WINDOW_INSTANCE_SYNC_VALIDATION);
    volkLoadInstanceTable(&instance_api_, instance_);

    if (enable_validation) {
        if (instance_api_.vkCreateDebugUtilsMessengerEXT == nullptr ||
            instance_api_.vkDestroyDebugUtilsMessengerEXT == nullptr)
            refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_VALIDATION,
                   "The loader cannot create a validation messenger");
        create_handle(
            validation_.messenger,
            [&](auto* out) { return instance_api_.vkCreateDebugUtilsMessengerEXT(instance_, &debug, nullptr, out); },
            {"vkCreateDebugUtilsMessengerEXT", "Could not create the validation messenger"});
        validation_.armed = true;
    }
}

void device::create_device() {
    const float priority = 1;
    auto queue = info<VkDeviceQueueCreateInfo>(VK_STRUCTURE_TYPE_DEVICE_QUEUE_CREATE_INFO);
    queue.queueFamilyIndex = physical.queue_family;
    queue.queueCount = 1;
    queue.pQueuePriorities = &priority;
    std::array queues{queue, queue};
    const auto& presentation = physical.presentation;
    const bool split_queues = presentation && presentation->present_family != physical.queue_family;
    if (split_queues)
        queues[1].queueFamilyIndex = presentation->present_family;
    auto features12 = info<VkPhysicalDeviceVulkan12Features>(VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_2_FEATURES);
    features12.timelineSemaphore = VK_TRUE;
    auto features13 = info<VkPhysicalDeviceVulkan13Features>(VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_3_FEATURES);
    features13.synchronization2 = VK_TRUE;
    features13.dynamicRendering = VK_TRUE;
    features12.pNext = &features13;
    VkPhysicalDeviceFeatures available{};
    instance_api_.vkGetPhysicalDeviceFeatures(physical.handle, &available);
    sampler_anisotropy = available.samplerAnisotropy != 0;
    sampler_lod_bias = !physical.portability_subset || physical.portability_sampler_lod_bias;
    enabled_features.samplerAnisotropy = available.samplerAnisotropy;
    enabled_features.imageCubeArray = available.imageCubeArray;
    enabled_features.depthClamp = available.depthClamp;
    enabled_features.fillModeNonSolid = available.fillModeNonSolid;
    enabled_features.independentBlend = available.independentBlend;
    enabled_features.shaderStorageImageExtendedFormats = available.shaderStorageImageExtendedFormats;
    enabled_features.shaderStorageImageReadWithoutFormat = available.shaderStorageImageReadWithoutFormat;
    enabled_features.shaderStorageImageWriteWithoutFormat = available.shaderStorageImageWriteWithoutFormat;
    enabled_features.fragmentStoresAndAtomics = available.fragmentStoresAndAtomics;
    enabled_features.vertexPipelineStoresAndAtomics = available.vertexPipelineStoresAndAtomics;
    auto desc = info<VkDeviceCreateInfo>(VK_STRUCTURE_TYPE_DEVICE_CREATE_INFO);
    desc.pNext = &features12;
    desc.pEnabledFeatures = &enabled_features;
    desc.queueCreateInfoCount = split_queues ? 2u : 1u;
    desc.pQueueCreateInfos = queues.data();
    std::array<const char*, 4> extensions{};
    if (presentation)
        extensions.at(desc.enabledExtensionCount++) = VK_KHR_SWAPCHAIN_EXTENSION_NAME;
    portability_subset_features portability;
    if (physical.portability_subset) {
        portability.samplerMipLodBias = physical.portability_sampler_lod_bias ? VK_TRUE : VK_FALSE;
        portability.pNext = &features12;
        desc.pNext = &portability;
        extensions.at(desc.enabledExtensionCount++) = portability_subset_extension;
    }
    auto executable = info<VkPhysicalDevicePipelineExecutablePropertiesFeaturesKHR>(
        VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PIPELINE_EXECUTABLE_PROPERTIES_FEATURES_KHR);
    if (pipeline_capture_flags() != 0) {
        executable.pipelineExecutableInfo = VK_TRUE;
        features13.pNext = &executable;
        extensions.at(desc.enabledExtensionCount++) = VK_KHR_PIPELINE_EXECUTABLE_PROPERTIES_EXTENSION_NAME;
    }
    auto maintenance = info<VkPhysicalDeviceSwapchainMaintenance1FeaturesKHR>(
        VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_SWAPCHAIN_MAINTENANCE_1_FEATURES_KHR);
    if (presentation && presentation->fence_extension != nullptr) {
        maintenance.swapchainMaintenance1 = VK_TRUE;
        maintenance.pNext = features13.pNext;
        features13.pNext = &maintenance;
        extensions.at(desc.enabledExtensionCount++) = presentation->fence_extension;
        const bool khr = std::strcmp(presentation->fence_extension, VK_KHR_SWAPCHAIN_MAINTENANCE_1_EXTENSION_NAME) == 0;
        device_features_ |=
            abi_u32(khr ? KHAOZ_GPU_WINDOW_DEVICE_KHR_PRESENT_FENCE : KHAOZ_GPU_WINDOW_DEVICE_EXT_PRESENT_FENCE);
    } else if (present_fences_.requested) {
        device_features_ |= abi_u32(KHAOZ_GPU_WINDOW_DEVICE_PRESENT_QUEUE_IDLE);
    }
    desc.ppEnabledExtensionNames = extensions.data();
    create_handle(handle, [&](auto* out) { return instance_api_.vkCreateDevice(physical.handle, &desc, nullptr, out); },
                  {"vkCreateDevice", "Could not create the GPU device"});
    if (std::ranges::any_of(extensions, [](const char* extension) {
            return extension != nullptr && std::strcmp(extension, VK_KHR_SWAPCHAIN_EXTENSION_NAME) == 0;
        }))
        device_features_ |= abi_u32(KHAOZ_GPU_WINDOW_DEVICE_SWAPCHAIN);
    if (features13.dynamicRendering)
        device_features_ |= abi_u32(KHAOZ_GPU_WINDOW_DEVICE_DYNAMIC_RENDERING);
    if (features13.synchronization2)
        device_features_ |= abi_u32(KHAOZ_GPU_WINDOW_DEVICE_SYNCHRONIZATION_2);
    if (features12.timelineSemaphore)
        device_features_ |= abi_u32(KHAOZ_GPU_WINDOW_DEVICE_TIMELINE_SEMAPHORE);
    {
        std::lock_guard setup(loader_setup);
        vkGetDeviceProcAddr = instance_api_.vkGetDeviceProcAddr;
        volkLoadDeviceTable(&api, handle);
    }
    api.vkGetDeviceQueue(handle, physical.queue_family, 0, &queue_);
    if (split_queues)
        api.vkGetDeviceQueue(handle, presentation->present_family, 0, &present_queue_);
    else if (presentation)
        present_queue_ = queue_;

    auto type = info<VkSemaphoreTypeCreateInfo>(VK_STRUCTURE_TYPE_SEMAPHORE_TYPE_CREATE_INFO);
    type.semaphoreType = VK_SEMAPHORE_TYPE_TIMELINE;
    auto semaphore = info<VkSemaphoreCreateInfo>(VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO);
    semaphore.pNext = &type;
    create_handle(timeline_, [&](auto* out) { return api.vkCreateSemaphore(handle, &semaphore, nullptr, out); },
                  {"vkCreateSemaphore", "Could not create the completion timeline"});
}

void device::require_image_support(const VkImageCreateInfo& image) const {
    VkImageFormatProperties properties{};
    auto result = instance_api_.vkGetPhysicalDeviceImageFormatProperties(
        physical.handle, image.format, image.imageType, image.tiling, image.usage, image.flags, &properties);
    if (result == VK_ERROR_FORMAT_NOT_SUPPORTED ||
        (result == VK_SUCCESS &&
         (image.extent.width > properties.maxExtent.width || image.extent.height > properties.maxExtent.height ||
          image.mipLevels > properties.maxMipLevels || image.arrayLayers > properties.maxArrayLayers ||
          (properties.sampleCounts & image.samples) == 0))) {
        refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED,
               "The adapter does not support the requested texture");
    }
    check(result, {"vkGetPhysicalDeviceImageFormatProperties", "Could not query texture format support"});
}

bool device::supports_color_blend(VkFormat format) const {
    VkFormatProperties properties{};
    instance_api_.vkGetPhysicalDeviceFormatProperties(physical.handle, format, &properties);
    return (properties.optimalTilingFeatures & gpu::abi_u32(VK_FORMAT_FEATURE_COLOR_ATTACHMENT_BLEND_BIT)) != 0;
}

khaoz_gpu_device_info device::describe() const {
    static_assert(sizeof(physical.properties.deviceName) == sizeof(khaoz_gpu_device_info::adapter_name));
    khaoz_gpu_device_info description{};
    std::memcpy(description.adapter_name, physical.properties.deviceName, sizeof(description.adapter_name));
    description.adapter_name[sizeof(description.adapter_name) - 1] = '\0';
    description.validation_armed = validation_.armed;
    description.validation_errors = validation_.errors.load(std::memory_order_relaxed);
    description.software_adapter = physical.properties.deviceType == VK_PHYSICAL_DEVICE_TYPE_CPU || physical.llvmpipe;
    description.device_lost = is_lost();
    description.sampler_anisotropy = sampler_anisotropy;
    description.sampler_lod_bias = sampler_lod_bias;
    description.shader_float_controls = physical.shader_float_controls;
    description.color_attachment_formats = color_attachment_formats_;
    description.sampled_color_attachment_formats = sampled_color_attachment_formats_;
    description.depth_attachment_formats = depth_attachment_formats_;
    description.sampled_depth_attachment_formats = sampled_depth_attachment_formats_;
    description.max_color_attachments =
        std::min<uint32_t>({KHAOZ_GPU_MAX_COLOR_ATTACHMENTS, physical.properties.limits.maxColorAttachments,
                            physical.properties.limits.maxFragmentOutputAttachments});
    description.max_render_texture_dimension = max_render_texture_dimension_;
    return description;
}

device::device(uint32_t frames_in_flight)
    : uniforms(frames_in_flight), descriptors(api, handle, {this, [](void* context, VkResult result) noexcept {
                                                                static_cast<device*>(context)->report_driver_failure(
                                                                    "vkFreeDescriptorSets", result);
                                                            }}) {}

void device::report_driver_failure(const char* operation, VkResult result) noexcept {
    char message[128]{};
    std::snprintf(message, sizeof(message), "%s failed with Vulkan result %d", operation, static_cast<int>(result));
    auto diagnostic =
        info<VkDebugUtilsMessengerCallbackDataEXT>(VK_STRUCTURE_TYPE_DEBUG_UTILS_MESSENGER_CALLBACK_DATA_EXT);
    diagnostic.pMessageIdName = operation;
    diagnostic.messageIdNumber = static_cast<int32_t>(result);
    diagnostic.pMessage = message;
    validation_.report(VK_DEBUG_UTILS_MESSAGE_SEVERITY_ERROR_BIT_EXT, diagnostic);
}

device::active_operation::active_operation(device& owner) : owner_(owner) {
    if (!owner_.activity_.enter())
        gpu::refuse(KHAOZ_ERROR_FAULTED, KHAOZ_GPU_REASON_DEVICE_STATE, "The GPU device is closing");
}

device::active_operation::active_operation(device& owner, const device_state_lock&) : owner_(owner) {
    owner_.activity_.retain_under_state();
}

device::active_operation::~active_operation() { owner_.activity_.leave(); }

device::unlocked_operation::unlocked_operation(device& owner, device_state_lock& lock)
    : active_(owner, lock), lock_(lock) {
    lock_.unlock();
}

device::unlocked_operation::~unlocked_operation() { lock_.lock(); }

void device::release_child(device_state_lock& lock, std::shared_ptr<const void> child) {
    while_unlocked(lock, [&] {
        child.reset();
        descriptors.retry_pending();
    });
}

void device::close(device_state_lock& lock) {
    require_open();
    validation_.reserve_teardown(token_);
    activity_.close_admission();
    const bool windowed = window_frames_.framebuffer_token != 0;
    window_frames_.close_pending = windowed;
    lock.unlock();
    try {
        if (windowed) {
            close_window_frames();
        } else {
            const std::unique_lock queue(submission_gate);
            const auto result = api.vkDeviceWaitIdle(handle);
            if (result == VK_ERROR_DEVICE_LOST)
                publish_fault(result, "vkDeviceWaitIdle");
            else
                check(result, {"vkDeviceWaitIdle", "Could not drain the device for teardown"});
        }
    } catch (...) {
        lock.lock();
        cancel_close();
        throw;
    }
    lock.lock();
    activity_.quiesce(lock);
}

void device::require_window_owner() const {
    if (window_owner_ != std::thread::id{} && window_owner_ != std::this_thread::get_id())
        gpu::refuse_window(KHAOZ_ERROR_WRONG_OWNER, KHAOZ_GPU_REASON_WINDOW_THREAD,
                           "Use Vulkan presentation on its window owner thread", {.kind = window_kind_});
}

device::~device() { release(); }

void device::release() noexcept {
    if (handle != VK_NULL_HANDLE) {
        texture_setup_.reset();
        detached_texture_setup_.clear();
        pending_.clear();
        window_frames_.current.reset();
        window_frames_.orphan.reset();
        window_frames_.generation.reset();
        window_frames_.retiring.clear();
        cached_pipelines.clear();
        pipeline_layouts.clear();
        descriptors.clear();
        descriptor_layouts.clear();
        shader_modules.clear();
        for (auto& chunk : free_uploads_)
            chunk.reset();
        if (allocator != nullptr)
            vmaDestroyAllocator(allocator);
        if (timeline_ != VK_NULL_HANDLE)
            api.vkDestroySemaphore(handle, timeline_, nullptr);
        api.vkDestroyDevice(handle, nullptr);
        handle = VK_NULL_HANDLE;
    }
    surface_.reset();
    if (validation_.messenger != VK_NULL_HANDLE) {
        instance_api_.vkDestroyDebugUtilsMessengerEXT(instance_, validation_.messenger, nullptr);
        validation_.messenger = VK_NULL_HANDLE;
    }
    if (instance_ != VK_NULL_HANDLE) {
        instance_api_.vkDestroyInstance(instance_, nullptr);
        instance_ = VK_NULL_HANDLE;
    }
    validation_.finish(token_);
    if (window_lease_ != nullptr) {
        module_.reset();
        window_lease_.reset();
    }
}

} // namespace khaoz::vulkan
