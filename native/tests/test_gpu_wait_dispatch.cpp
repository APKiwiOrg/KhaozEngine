#include "gpu_wait_control.hpp"

#include <algorithm>
#include <atomic>
#include <cstdio>
#include <memory>
#include <string_view>
#include <vector>
#include <vulkan/vulkan.h>

namespace khaoz::gpu::test {
namespace {

template <class F> F cast_proc(PFN_vkVoidFunction address) {
    // Vulkan dispatch requires casting the erased address to the named function's signature.
    // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
    return reinterpret_cast<F>(address);
}

template <class F> F require_proc(PFN_vkVoidFunction address) {
    REQUIRE(address != nullptr);
    return cast_proc<F>(address);
}

struct instance_deleter {
    PFN_vkGetInstanceProcAddr resolve;

    void operator()(VkInstance instance) const {
        cast_proc<PFN_vkDestroyInstance>(resolve(instance, "vkDestroyInstance"))(instance, nullptr);
    }
};

class validated_instance {
  public:
    explicit validated_instance(PFN_vkGetInstanceProcAddr get) : get_(get), instance_(nullptr, instance_deleter{get}) {
        VkDebugUtilsMessengerCreateInfoEXT debug{};
        debug.sType = VK_STRUCTURE_TYPE_DEBUG_UTILS_MESSENGER_CREATE_INFO_EXT;
        debug.messageSeverity = VK_DEBUG_UTILS_MESSAGE_SEVERITY_ERROR_BIT_EXT;
        debug.messageType =
            VK_DEBUG_UTILS_MESSAGE_TYPE_GENERAL_BIT_EXT | VK_DEBUG_UTILS_MESSAGE_TYPE_VALIDATION_BIT_EXT;
        debug.pUserData = this;
        debug.pfnUserCallback = [](VkDebugUtilsMessageSeverityFlagBitsEXT, VkDebugUtilsMessageTypeFlagsEXT,
                                   const VkDebugUtilsMessengerCallbackDataEXT* message, void* context) -> VkBool32 {
            auto& owner = *static_cast<validated_instance*>(context);
            ++owner.errors;
            if (message->pMessageIdName != nullptr &&
                std::string_view{message->pMessageIdName} == "KE-fixture-held-fence")
                ++owner.held_fences;
            std::fprintf(stderr, "%s\n", message->pMessage);
            return VK_TRUE;
        };
        VkApplicationInfo app{};
        app.sType = VK_STRUCTURE_TYPE_APPLICATION_INFO;
        app.apiVersion = VK_API_VERSION_1_3;
        const char* layer = "VK_LAYER_KHRONOS_validation";
        const char* extensions[]{VK_EXT_DEBUG_UTILS_EXTENSION_NAME, VK_KHR_PORTABILITY_ENUMERATION_EXTENSION_NAME};
        VkInstanceCreateInfo desc{};
        desc.sType = VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO;
        desc.pNext = &debug;
        desc.pApplicationInfo = &app;
        desc.enabledLayerCount = 1;
        desc.ppEnabledLayerNames = &layer;
        desc.enabledExtensionCount = 1;
        desc.ppEnabledExtensionNames = extensions;
#if defined(__APPLE__)
        desc.flags = VK_INSTANCE_CREATE_ENUMERATE_PORTABILITY_BIT_KHR;
        desc.enabledExtensionCount = 2;
#endif
        const auto create = require_proc<PFN_vkCreateInstance>(get_(VK_NULL_HANDLE, "vkCreateInstance"));
        VkInstance instance{};
        const auto status = create(&desc, nullptr, &instance);
        if (status == VK_SUCCESS)
            instance_.reset(instance);
        REQUIRE(status == VK_SUCCESS);
        REQUIRE(proc<PFN_vkCreateDebugUtilsMessengerEXT>("vkCreateDebugUtilsMessengerEXT")(instance, &debug, nullptr,
                                                                                           &messenger_) == VK_SUCCESS);
    }

    ~validated_instance() {
        proc<PFN_vkDestroyDebugUtilsMessengerEXT>("vkDestroyDebugUtilsMessengerEXT")(instance_.get(), messenger_,
                                                                                     nullptr);
    }

    validated_instance(const validated_instance&) = delete;
    validated_instance& operator=(const validated_instance&) = delete;

    template <class F> F proc(const char* name) const { return require_proc<F>(get_(instance_.get(), name)); }

    VkPhysicalDevice physical() const {
        const auto enumerate = proc<PFN_vkEnumeratePhysicalDevices>("vkEnumeratePhysicalDevices");
        uint32_t count{};
        REQUIRE(enumerate(instance_.get(), &count, nullptr) == VK_SUCCESS);
        REQUIRE(count != 0);
        std::vector<VkPhysicalDevice> devices(count);
        REQUIRE(enumerate(instance_.get(), &count, devices.data()) == VK_SUCCESS);
        return devices.front();
    }

    std::atomic_uint32_t errors{};
    std::atomic_uint32_t held_fences{};

  private:
    PFN_vkGetInstanceProcAddr get_;
    std::unique_ptr<VkInstance_T, instance_deleter> instance_;
    VkDebugUtilsMessengerEXT messenger_{};
};

enum class queue_lookup : uint8_t { device, instance };

struct device_deleter {
    PFN_vkGetDeviceProcAddr resolve;

    void operator()(VkDevice device) const {
        cast_proc<PFN_vkDestroyDevice>(resolve(device, "vkDestroyDevice"))(device, nullptr);
    }
};

class queue_device {
  public:
    explicit queue_device(const validated_instance& instance, queue_lookup lookup = queue_lookup::device,
                          const char* extension = nullptr)
        : get_(instance.proc<PFN_vkGetDeviceProcAddr>("vkGetDeviceProcAddr")), device_(nullptr, device_deleter{get_}) {
        const auto physical = instance.physical();
        const auto properties =
            instance.proc<PFN_vkGetPhysicalDeviceQueueFamilyProperties>("vkGetPhysicalDeviceQueueFamilyProperties");
        uint32_t count{};
        properties(physical, &count, nullptr);
        std::vector<VkQueueFamilyProperties> families(count);
        properties(physical, &count, families.data());
        const auto selected = std::ranges::find_if(
            families, [](const auto& family) { return (family.queueFlags & VK_QUEUE_GRAPHICS_BIT) != 0; });
        REQUIRE(selected != families.end());
        family_ = static_cast<uint32_t>(selected - families.begin());
        const auto enumerate =
            instance.proc<PFN_vkEnumerateDeviceExtensionProperties>("vkEnumerateDeviceExtensionProperties");
        REQUIRE(enumerate(physical, nullptr, &count, nullptr) == VK_SUCCESS);
        std::vector<VkExtensionProperties> extensions(count);
        REQUIRE(enumerate(physical, nullptr, &count, extensions.data()) == VK_SUCCESS);
        const char* portability = "VK_KHR_portability_subset";
        const bool has_portability = std::ranges::any_of(extensions, [portability](const auto& entry) {
            return std::string_view{entry.extensionName} == portability;
        });
        std::vector<const char*> enabled;
        if (has_portability)
            enabled.push_back(portability);
        if (extension != nullptr)
            enabled.push_back(extension);
        const float priority = 1;
        VkDeviceQueueCreateInfo queue{};
        queue.sType = VK_STRUCTURE_TYPE_DEVICE_QUEUE_CREATE_INFO;
        queue.queueFamilyIndex = family_;
        queue.queueCount = 1;
        queue.pQueuePriorities = &priority;
        VkPhysicalDeviceSynchronization2Features sync{};
        sync.sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_SYNCHRONIZATION_2_FEATURES;
        sync.synchronization2 = VK_TRUE;
        VkPhysicalDeviceTimelineSemaphoreFeatures timeline{};
        timeline.sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_TIMELINE_SEMAPHORE_FEATURES;
        timeline.pNext = &sync;
        timeline.timelineSemaphore = VK_TRUE;
        VkDeviceCreateInfo desc{};
        desc.sType = VK_STRUCTURE_TYPE_DEVICE_CREATE_INFO;
        desc.pNext = &timeline;
        desc.queueCreateInfoCount = 1;
        desc.pQueueCreateInfos = &queue;
        desc.enabledExtensionCount = static_cast<uint32_t>(enabled.size());
        desc.ppEnabledExtensionNames = enabled.data();
        VkDevice device{};
        const auto status = instance.proc<PFN_vkCreateDevice>("vkCreateDevice")(physical, &desc, nullptr, &device);
        if (status == VK_SUCCESS)
            device_.reset(device);
        REQUIRE(status == VK_SUCCESS);
        if (lookup == queue_lookup::instance) {
            VkDeviceQueueInfo2 info{};
            info.sType = VK_STRUCTURE_TYPE_DEVICE_QUEUE_INFO_2;
            info.queueFamilyIndex = family_;
            instance.proc<PFN_vkGetDeviceQueue2>("vkGetDeviceQueue2")(device, &info, &queue_);
        } else {
            proc<PFN_vkGetDeviceQueue>("vkGetDeviceQueue")(device, family_, 0, &queue_);
        }
        REQUIRE(queue_ != VK_NULL_HANDLE);
    }

    ~queue_device() {
        if (submitted_)
            idle();
        if (pool_ != VK_NULL_HANDLE)
            proc<PFN_vkDestroyCommandPool>("vkDestroyCommandPool")(device_.get(), pool_, nullptr);
        if (completion_ != VK_NULL_HANDLE)
            proc<PFN_vkDestroySemaphore>("vkDestroySemaphore")(device_.get(), completion_, nullptr);
        if (fence_ != VK_NULL_HANDLE)
            destroy_fence();
    }

    queue_device(const queue_device&) = delete;
    queue_device& operator=(const queue_device&) = delete;

    void submit() {
        VkFenceCreateInfo fence{};
        fence.sType = VK_STRUCTURE_TYPE_FENCE_CREATE_INFO;
        REQUIRE(proc<PFN_vkCreateFence>("vkCreateFence")(device_.get(), &fence, nullptr, &fence_) == VK_SUCCESS);
        VkSemaphoreTypeCreateInfo type{};
        type.sType = VK_STRUCTURE_TYPE_SEMAPHORE_TYPE_CREATE_INFO;
        type.semaphoreType = VK_SEMAPHORE_TYPE_TIMELINE;
        VkSemaphoreCreateInfo desc{};
        desc.sType = VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO;
        desc.pNext = &type;
        REQUIRE(proc<PFN_vkCreateSemaphore>("vkCreateSemaphore")(device_.get(), &desc, nullptr, &completion_) ==
                VK_SUCCESS);
        VkSemaphoreSubmitInfo signal{};
        signal.sType = VK_STRUCTURE_TYPE_SEMAPHORE_SUBMIT_INFO;
        signal.semaphore = completion_;
        signal.value = 1;
        signal.stageMask = VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT;
        VkSubmitInfo2 work{};
        work.sType = VK_STRUCTURE_TYPE_SUBMIT_INFO_2;
        work.signalSemaphoreInfoCount = 1;
        work.pSignalSemaphoreInfos = &signal;
        REQUIRE(proc<PFN_vkQueueSubmit2>("vkQueueSubmit2")(queue_, 1, &work, fence_) == VK_SUCCESS);
        submitted_ = true;
    }

    void complete() {
        const uint64_t expected = 1;
        VkSemaphoreWaitInfo wait{};
        wait.sType = VK_STRUCTURE_TYPE_SEMAPHORE_WAIT_INFO;
        wait.semaphoreCount = 1;
        wait.pSemaphores = &completion_;
        wait.pValues = &expected;
        REQUIRE(proc<PFN_vkWaitSemaphores>("vkWaitSemaphores")(device_.get(), &wait, forever) == VK_SUCCESS);
        REQUIRE(idle() == VK_SUCCESS);
        submitted_ = false;
    }

    VkResult wait_fence(uint64_t timeout) const {
        return proc<PFN_vkWaitForFences>("vkWaitForFences")(device_.get(), 1, &fence_, VK_TRUE, timeout);
    }

    VkResult reset_fence() const { return proc<PFN_vkResetFences>("vkResetFences")(device_.get(), 1, &fence_); }

    void destroy_fence() {
        proc<PFN_vkDestroyFence>("vkDestroyFence")(device_.get(), fence_, nullptr);
        fence_ = VK_NULL_HANDLE;
    }

    bool exposes(const char* name) const { return get_(device_.get(), name) != nullptr; }

    VkResult submit_empty(const char* name = "vkQueueSubmit2") const {
        VkSubmitInfo2 work{};
        work.sType = VK_STRUCTURE_TYPE_SUBMIT_INFO_2;
        return proc<PFN_vkQueueSubmit2>(name)(queue_, 1, &work, fence_);
    }

    VkResult idle() const { return proc<PFN_vkDeviceWaitIdle>("vkDeviceWaitIdle")(device_.get()); }

    void lose(const wait_control& fixture) const {
        uint64_t value{};
        fixture.invoke(gpu_fixture_command::lose_next_counter_read);
        REQUIRE(proc<PFN_vkGetSemaphoreCounterValue>("vkGetSemaphoreCounterValue")(device_.get(), completion_,
                                                                                   &value) == VK_ERROR_DEVICE_LOST);
    }

    void complete_by_queue() {
        REQUIRE(proc<PFN_vkQueueWaitIdle>("vkQueueWaitIdle")(queue_) == VK_SUCCESS);
        submitted_ = false;
    }

    uint64_t completion() const {
        uint64_t value{};
        REQUIRE(proc<PFN_vkGetSemaphoreCounterValue>("vkGetSemaphoreCounterValue")(device_.get(), completion_,
                                                                                   &value) == VK_SUCCESS);
        return value;
    }

    VkCommandBuffer begin() {
        VkCommandPoolCreateInfo pool{};
        pool.sType = VK_STRUCTURE_TYPE_COMMAND_POOL_CREATE_INFO;
        pool.queueFamilyIndex = family_;
        REQUIRE(proc<PFN_vkCreateCommandPool>("vkCreateCommandPool")(device_.get(), &pool, nullptr, &pool_) ==
                VK_SUCCESS);
        VkCommandBufferAllocateInfo allocate{};
        allocate.sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO;
        allocate.commandPool = pool_;
        allocate.level = VK_COMMAND_BUFFER_LEVEL_PRIMARY;
        allocate.commandBufferCount = 1;
        VkCommandBuffer commands{};
        REQUIRE(proc<PFN_vkAllocateCommandBuffers>("vkAllocateCommandBuffers")(device_.get(), &allocate, &commands) ==
                VK_SUCCESS);
        VkCommandBufferBeginInfo begin{};
        begin.sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO;
        REQUIRE(proc<PFN_vkBeginCommandBuffer>("vkBeginCommandBuffer")(commands, &begin) == VK_SUCCESS);
        return commands;
    }

  private:
    template <class F> F proc(const char* name) const { return require_proc<F>(get_(device_.get(), name)); }

    PFN_vkGetDeviceProcAddr get_;
    std::unique_ptr<VkDevice_T, device_deleter> device_;
    uint32_t family_{};
    VkQueue queue_{};
    VkSemaphore completion_{};
    VkFence fence_{};
    VkCommandPool pool_{};
    bool submitted_{};
};

} // namespace

TEST_SUITE("GpuWait") {
    TEST_CASE("SubmissionGatesAndTeardownFollowTheQueueDevice") {
        const wait_control fixture;
        const validated_instance instance(fixture.instance_resolver());
        {
            queue_device first(instance);
            {
                queue_device second(instance, queue_lookup::instance);
                // MoltenVK can share a Metal command queue between logical Vulkan devices.
                second.submit();
                CHECK(second.wait_fence(0) == VK_TIMEOUT);
                SUBCASE("fence wait releases the held submission") {
                    REQUIRE(second.wait_fence(forever) == VK_SUCCESS);
                }
                SUBCASE("queue idle releases the held submission") { second.complete_by_queue(); }
                CHECK(second.completion() == 1);
                first.submit();
            }
            REQUIRE(instance.errors.load() == 0);
            CHECK(first.completion() == 0);
            first.complete();
            CHECK(first.completion() == 1);
        }
        CHECK(instance.errors.load() == 0);
    }

    TEST_CASE("CachedCommandsSurviveUnrelatedInstanceDestruction") {
        const wait_control fixture;
        const validated_instance survivor(fixture.instance_resolver());
        {
            queue_device device(survivor);
            const auto commands = device.begin();
            const auto end = survivor.proc<PFN_vkEndCommandBuffer>("vkEndCommandBuffer");
            // Legacy teardown avoids relying on how the loader handles freed instance memory.
            fixture.invoke(gpu_fixture_command::enable_legacy_dispatch);
            {
                const validated_instance other(fixture.instance_resolver());
            }
            fixture.invoke(gpu_fixture_command::disable_legacy_dispatch);
            REQUIRE(end(commands) == VK_SUCCESS);
        }
        CHECK(survivor.errors.load() == 0);
    }

    TEST_CASE("FenceRemainsInUseWhileItsSubmissionIsHeld") {
        const wait_control fixture;
        const validated_instance instance(fixture.instance_resolver());
        {
            queue_device device(instance, queue_lookup::device, VK_KHR_SYNCHRONIZATION_2_EXTENSION_NAME);
            device.submit();
            REQUIRE(device.wait_fence(0) == VK_TIMEOUT);
            REQUIRE(instance.errors.load() == 0);
            uint32_t reports = 1;

            SUBCASE("reset a held fence") {
                CHECK(device.reset_fence() == VK_ERROR_VALIDATION_FAILED_EXT);
                CHECK(instance.errors.load() == 1);
                device.complete();
            }
            SUBCASE("destroy a held fence") {
                device.destroy_fence();
                // The unfixed loader would dispatch with the destroyed fence.
                if (instance.errors.load() == 0)
                    device.lose(fixture);
                CHECK(instance.errors.load() == 1);
                CHECK(device.idle() == VK_ERROR_DEVICE_LOST);
            }
            SUBCASE("submit twice with a held fence") {
                const char* name = "vkQueueSubmit2";
                SUBCASE("core name") {}
                SUBCASE("extension name") { name = "vkQueueSubmit2KHR"; }
                SUBCASE("ahead of an injected failure") {
                    fixture.invoke(gpu_fixture_command::delay_submission_failure);
                }
                const auto result = device.submit_empty(name);
                if (result == VK_SUCCESS)
                    device.lose(fixture);
                CHECK(result == VK_ERROR_VALIDATION_FAILED_EXT);
                CHECK(instance.errors.load() == 1);
            }
            SUBCASE("reset, reuse and destroy after completion") {
                device.complete();
                REQUIRE(device.reset_fence() == VK_SUCCESS);
                CHECK(device.wait_fence(0) == VK_TIMEOUT);
                REQUIRE(device.submit_empty() == VK_SUCCESS);
                REQUIRE(device.wait_fence(forever) == VK_SUCCESS);
                device.destroy_fence();
                CHECK(instance.errors.load() == 0);
                reports = 0;
            }
            CHECK(instance.held_fences.load() == reports);
        }
    }

    TEST_CASE("ExtensionSubmitIsAbsentWhereTheDeviceLacksIt") {
        const wait_control fixture;
        const validated_instance instance(fixture.instance_resolver());
        CHECK_FALSE(queue_device(instance).exposes("vkQueueSubmit2KHR"));
    }
}

} // namespace khaoz::gpu::test
