#include "gpu/vulkan/loader.hpp"

#include <cstdlib>
#include <string_view>

namespace {

using khaoz::vulkan::loader;

loader system_loader;
PFN_vkGetInstanceProcAddr instance_proc{};
PFN_vkGetDeviceProcAddr device_proc{};
VkDevice held_device{};
VkSemaphore gate{};
uint64_t submitted{};
uint64_t released{};

template <class Target, class Source> Target entry_point(Source address) {
    // Vulkan dispatch returns erased function pointers for the named Vulkan signatures.
    // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
    return reinterpret_cast<Target>(address);
}

template <class F> F find(VkDevice device, const char* name) { return entry_point<F>(device_proc(device, name)); }

VkResult release(VkDevice device) {
    if (released == submitted)
        return VK_SUCCESS;
    VkSemaphoreSignalInfo signal{};
    signal.sType = VK_STRUCTURE_TYPE_SEMAPHORE_SIGNAL_INFO;
    signal.semaphore = gate;
    signal.value = submitted;
    const auto result = find<PFN_vkSignalSemaphore>(device, "vkSignalSemaphore")(device, &signal);
    if (result == VK_SUCCESS)
        released = submitted;
    return result;
}

VKAPI_ATTR VkResult VKAPI_CALL submit(VkQueue queue, uint32_t count, const VkSubmitInfo2* submits, VkFence fence) {
    if (count != 1 || submits->waitSemaphoreInfoCount != 0)
        return VK_ERROR_INITIALIZATION_FAILED;
    if (gate == VK_NULL_HANDLE) {
        VkSemaphoreTypeCreateInfo type{};
        type.sType = VK_STRUCTURE_TYPE_SEMAPHORE_TYPE_CREATE_INFO;
        type.semaphoreType = VK_SEMAPHORE_TYPE_TIMELINE;
        VkSemaphoreCreateInfo desc{};
        desc.sType = VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO;
        desc.pNext = &type;
        const auto result =
            find<PFN_vkCreateSemaphore>(held_device, "vkCreateSemaphore")(held_device, &desc, nullptr, &gate);
        if (result != VK_SUCCESS)
            return result;
    }

    VkSemaphoreSubmitInfo hold{};
    hold.sType = VK_STRUCTURE_TYPE_SEMAPHORE_SUBMIT_INFO;
    hold.semaphore = gate;
    hold.value = submitted + 1;
    hold.stageMask = VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT;
    auto work = *submits;
    work.waitSemaphoreInfoCount = 1;
    work.pWaitSemaphoreInfos = &hold;
    const auto result = find<PFN_vkQueueSubmit2>(held_device, "vkQueueSubmit2")(queue, 1, &work, fence);
    if (result == VK_SUCCESS)
        ++submitted;
    return result;
}

VKAPI_ATTR VkResult VKAPI_CALL wait(VkDevice device, const VkSemaphoreWaitInfo* info, uint64_t timeout) {
    if (timeout != 0) {
        const auto result = release(device);
        if (result != VK_SUCCESS)
            return result;
    }
    return find<PFN_vkWaitSemaphores>(device, "vkWaitSemaphores")(device, info, timeout);
}

VKAPI_ATTR VkResult VKAPI_CALL idle(VkDevice device) {
    const auto result = release(device);
    if (result != VK_SUCCESS)
        return result;
    return find<PFN_vkDeviceWaitIdle>(device, "vkDeviceWaitIdle")(device);
}

VKAPI_ATTR void VKAPI_CALL destroy(VkDevice device, const VkAllocationCallbacks* allocator) {
    if (gate != VK_NULL_HANDLE) {
        find<PFN_vkDestroySemaphore>(device, "vkDestroySemaphore")(device, gate, nullptr);
        gate = VK_NULL_HANDLE;
    }
    find<PFN_vkDestroyDevice>(device, "vkDestroyDevice")(device, allocator);
    held_device = VK_NULL_HANDLE;
    submitted = released = 0;
}

VKAPI_ATTR PFN_vkVoidFunction VKAPI_CALL device_dispatch(VkDevice device, const char* name) {
    const std::string_view symbol{name};
    if (device != VK_NULL_HANDLE)
        held_device = device;
    if (symbol == "vkQueueSubmit2")
        return entry_point<PFN_vkVoidFunction>(submit);
    if (symbol == "vkWaitSemaphores")
        return entry_point<PFN_vkVoidFunction>(wait);
    if (symbol == "vkDeviceWaitIdle")
        return entry_point<PFN_vkVoidFunction>(idle);
    if (symbol == "vkDestroyDevice")
        return entry_point<PFN_vkVoidFunction>(destroy);
    return device_proc(device, name);
}

} // namespace

extern "C" __attribute__((visibility("default"))) VKAPI_ATTR PFN_vkVoidFunction VKAPI_CALL
vkGetInstanceProcAddr(VkInstance instance, const char* name) {
    if (instance_proc == nullptr)
        instance_proc = system_loader.open(std::getenv("KE_GPU_FIXTURE_SYSTEM_LOADER"));
    if (instance_proc == nullptr)
        return nullptr;
    const std::string_view symbol{name};
    if (symbol == "vkGetDeviceProcAddr" && instance != VK_NULL_HANDLE) {
        device_proc = entry_point<PFN_vkGetDeviceProcAddr>(instance_proc(instance, name));
        return entry_point<PFN_vkVoidFunction>(device_dispatch);
    }
    return instance_proc(instance, name);
}
