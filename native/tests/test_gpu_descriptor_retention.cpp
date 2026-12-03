#include <doctest/doctest.h>

#include "gpu/vulkan/dispatch.hpp"
#include "gpu/vulkan/resource_set.hpp"
#include "gpu/vulkan/sampler.hpp"
#include "gpu_mutex_observation.hpp"

#include <array>
#include <atomic>
#include <condition_variable>
#include <initializer_list>
#include <limits>
#include <mutex>
#include <thread>

struct VkDescriptorSetLayout_T {};
struct VkDescriptorPool_T {};
struct VkDescriptorSet_T {};
struct VkSampler_T {};
struct VkCommandPool_T {};
struct VkCommandBuffer_T {};
struct VkPipelineLayout_T {};
struct VkPipeline_T {};

struct VkDevice_T {
    VkDescriptorSetLayout_T layout;
    VkDescriptorPool_T pool;
    std::array<VkDescriptorSet_T, 3> sets;
    VkSampler_T sampler;
    VkCommandPool_T command_pool;
    VkCommandBuffer_T commands;
    VkPipelineLayout_T pipeline_layout;
    std::array<VkPipeline_T, 2> pipelines;
    std::array<bool, 2> pipelines_live{};
    size_t next_pipeline{};
    std::atomic_uint64_t completed{};
    size_t next_set{};
    std::atomic<uint32_t> live_sets{};
    std::mutex gate;
    std::condition_variable changed;
    bool hold_allocation{};
    bool allocation_parked{};
    bool allocation_finished{};
    VkDescriptorSet held_free{};
    bool free_parked{};
    uint64_t held_wait{};
    bool wait_parked{};
    bool hold_submit{};
    bool submit_parked{};
    bool hold_command_pool{};
    bool command_pool_parked{};
};

namespace {

constexpr auto forever = std::numeric_limits<uint64_t>::max();
thread_local VkDevice submit_fixture{};

VKAPI_ATTR void VKAPI_CALL layout_supported(VkDevice, const VkDescriptorSetLayoutCreateInfo*,
                                            VkDescriptorSetLayoutSupport* support) {
    support->supported = VK_TRUE;
}

template <class Handle, class Description, auto member>
VKAPI_ATTR VkResult VKAPI_CALL create(VkDevice device, const Description*, const VkAllocationCallbacks*, Handle* out) {
    *out = &(device->*member);
    return VK_SUCCESS;
}

template <class Handle> VKAPI_ATTR void VKAPI_CALL destroy(VkDevice, Handle, const VkAllocationCallbacks*) {}

VKAPI_ATTR VkResult VKAPI_CALL allocate_set(VkDevice device, const VkDescriptorSetAllocateInfo*, VkDescriptorSet* out) {
    {
        std::unique_lock lock(device->gate);
        if (device->hold_allocation) {
            device->allocation_parked = true;
            device->changed.notify_all();
            device->changed.wait(lock, [&] { return !device->hold_allocation; });
        }
    }
    ++device->live_sets;
    *out = &device->sets.at(device->next_set++);
    return VK_SUCCESS;
}

VKAPI_ATTR VkResult VKAPI_CALL free_set(VkDevice device, VkDescriptorPool, uint32_t, const VkDescriptorSet* set) {
    std::unique_lock lock(device->gate);
    if (device->held_free == *set) {
        device->free_parked = true;
        device->changed.notify_all();
        device->changed.wait(lock, [&] { return device->held_free == VK_NULL_HANDLE; });
    }
    --device->live_sets;
    return VK_SUCCESS;
}

VKAPI_ATTR void VKAPI_CALL write_set(VkDevice, uint32_t, const VkWriteDescriptorSet*, uint32_t,
                                     const VkCopyDescriptorSet*) {}

VKAPI_ATTR VkResult VKAPI_CALL create_pipeline(VkDevice device, VkPipelineCache, uint32_t,
                                               const VkGraphicsPipelineCreateInfo*, const VkAllocationCallbacks*,
                                               VkPipeline* out) {
    const auto index = device->next_pipeline++;
    device->pipelines_live.at(index) = true;
    *out = &device->pipelines.at(index);
    return VK_SUCCESS;
}

VKAPI_ATTR void VKAPI_CALL destroy_pipeline(VkDevice device, VkPipeline pipeline, const VkAllocationCallbacks*) {
    for (size_t i = 0; i < device->pipelines.size(); ++i) {
        if (&device->pipelines[i] == pipeline)
            device->pipelines_live[i] = false;
    }
}

VKAPI_ATTR VkResult VKAPI_CALL allocate_commands(VkDevice device, const VkCommandBufferAllocateInfo*,
                                                 VkCommandBuffer* out) {
    *out = &device->commands;
    return VK_SUCCESS;
}

VKAPI_ATTR VkResult VKAPI_CALL create_command_pool(VkDevice device, const VkCommandPoolCreateInfo*,
                                                   const VkAllocationCallbacks*, VkCommandPool* result) {
    std::unique_lock lock(device->gate);
    if (device->hold_command_pool) {
        device->command_pool_parked = true;
        device->changed.notify_all();
        device->changed.wait(lock, [&] { return !device->hold_command_pool; });
    }
    *result = &device->command_pool;
    return VK_SUCCESS;
}

VKAPI_ATTR VkResult VKAPI_CALL begin_commands(VkCommandBuffer, const VkCommandBufferBeginInfo*) { return VK_SUCCESS; }
VKAPI_ATTR VkResult VKAPI_CALL end_commands(VkCommandBuffer) { return VK_SUCCESS; }
VKAPI_ATTR VkResult VKAPI_CALL submit_commands(VkQueue, uint32_t, const VkSubmitInfo2*, VkFence) {
    auto* device = submit_fixture;
    if (device == nullptr)
        return VK_SUCCESS;
    std::unique_lock lock(device->gate);
    if (device->hold_submit) {
        device->submit_parked = true;
        device->changed.notify_all();
        device->changed.wait(lock, [&] { return !device->hold_submit; });
    }
    return VK_SUCCESS;
}

VKAPI_ATTR VkResult VKAPI_CALL semaphore_value(VkDevice device, VkSemaphore, uint64_t* out) {
    *out = device->completed;
    return VK_SUCCESS;
}

VKAPI_ATTR VkResult VKAPI_CALL wait_semaphore(VkDevice device, const VkSemaphoreWaitInfo* info, uint64_t) {
    std::unique_lock lock(device->gate);
    if (device->held_wait == *info->pValues) {
        device->wait_parked = true;
        device->changed.notify_all();
        device->changed.wait(lock, [&] { return device->held_wait == 0; });
    }
    return device->completed >= *info->pValues ? VK_SUCCESS : VK_TIMEOUT;
}

VKAPI_ATTR VkResult VKAPI_CALL wait_idle(VkDevice) { return VK_SUCCESS; }

VKAPI_ATTR void VKAPI_CALL bind_pipeline(VkCommandBuffer, VkPipelineBindPoint, VkPipeline) {}

VKAPI_ATTR void VKAPI_CALL destroy_device(VkDevice, const VkAllocationCallbacks*) {}

class retirement_device {
  public:
    retirement_device() {
        using khaoz::vulkan::device;
        const auto owner = std::make_shared<device>();
        owner->handle = &driver;
        owner->physical.properties.limits.maxSamplerAnisotropy = 1;
        auto& api = owner->api;
        api.vkGetDescriptorSetLayoutSupport = layout_supported;
        api.vkCreateDescriptorSetLayout =
            create<VkDescriptorSetLayout, VkDescriptorSetLayoutCreateInfo, &VkDevice_T::layout>;
        api.vkDestroyDescriptorSetLayout = destroy<VkDescriptorSetLayout>;
        api.vkCreateDescriptorPool = create<VkDescriptorPool, VkDescriptorPoolCreateInfo, &VkDevice_T::pool>;
        api.vkDestroyDescriptorPool = destroy<VkDescriptorPool>;
        api.vkAllocateDescriptorSets = allocate_set;
        api.vkFreeDescriptorSets = free_set;
        api.vkUpdateDescriptorSets = write_set;
        api.vkCreateSampler = create<VkSampler, VkSamplerCreateInfo, &VkDevice_T::sampler>;
        api.vkDestroySampler = destroy<VkSampler>;
        api.vkCreateCommandPool = create_command_pool;
        api.vkDestroyCommandPool = destroy<VkCommandPool>;
        api.vkAllocateCommandBuffers = allocate_commands;
        api.vkBeginCommandBuffer = begin_commands;
        api.vkEndCommandBuffer = end_commands;
        api.vkQueueSubmit2 = submit_commands;
        api.vkGetSemaphoreCounterValue = semaphore_value;
        api.vkWaitSemaphores = wait_semaphore;
        api.vkDeviceWaitIdle = wait_idle;
        api.vkDestroyDevice = destroy_device;
        api.vkCreatePipelineLayout = create<VkPipelineLayout, VkPipelineLayoutCreateInfo, &VkDevice_T::pipeline_layout>;
        api.vkDestroyPipelineLayout = destroy<VkPipelineLayout>;
        api.vkCreateGraphicsPipelines = create_pipeline;
        api.vkDestroyPipeline = destroy_pipeline;
        api.vkCmdBindPipeline = bind_pipeline;
        id = khaoz::gpu::registry().add_device(owner);
        owner->bind_token(id);
    }

    ~retirement_device() { khaoz_gpu_device_destroy(id, nullptr); }
    retirement_device(const retirement_device&) = delete;
    retirement_device& operator=(const retirement_device&) = delete;

    VkDevice_T driver{};
    khaoz_gpu_handle id{};
};

struct sampler_binding {
    explicit sampler_binding(khaoz_gpu_handle owner) {
        using khaoz::gpu::abi_u32;
        const khaoz_gpu_sampler_desc sampler_desc{sizeof(sampler_desc),
                                                  KHAOZ_GPU_DESCRIPTOR_VERSION,
                                                  abi_u32(KHAOZ_GPU_FILTER_POINT),
                                                  abi_u32(KHAOZ_GPU_ADDRESS_CLAMP),
                                                  abi_u32(KHAOZ_GPU_ADDRESS_CLAMP),
                                                  abi_u32(KHAOZ_GPU_ADDRESS_CLAMP),
                                                  0,
                                                  0};
        REQUIRE(khaoz_gpu_sampler_create(owner, &sampler_desc, &sampler_id, nullptr) == KHAOZ_OK);
        const khaoz_gpu_resource_layout_element element{sizeof(element), KHAOZ_GPU_DESCRIPTOR_VERSION,
                                                        abi_u32(KHAOZ_GPU_RESOURCE_SAMPLER),
                                                        abi_u32(KHAOZ_GPU_SHADER_FRAGMENT), 0};
        const khaoz_gpu_resource_layout_desc layout_desc{sizeof(layout_desc), KHAOZ_GPU_DESCRIPTOR_VERSION, &element,
                                                         1};
        REQUIRE(khaoz_gpu_resource_layout_create(owner, &layout_desc, &layout, nullptr) == KHAOZ_OK);
    }

    khaoz_status allocate(khaoz_gpu_handle owner, khaoz_gpu_handle& set_id) const {
        const khaoz_gpu_resource_binding binding{sizeof(binding), KHAOZ_GPU_DESCRIPTOR_VERSION, sampler_id, 0, 0};
        const khaoz_gpu_resource_set_desc set_desc{sizeof(set_desc), KHAOZ_GPU_DESCRIPTOR_VERSION, layout, &binding, 1};
        return khaoz_gpu_resource_set_create(owner, &set_desc, &set_id, nullptr);
    }

    khaoz_gpu_handle layout{};
    khaoz_gpu_handle sampler_id{};
};

khaoz_gpu_handle record_sets(const retirement_device& device, std::initializer_list<khaoz_gpu_handle> sets) {
    const auto owner = device.id;
    khaoz_gpu_handle commands{};
    REQUIRE(khaoz_gpu_commands_create(owner, &commands, nullptr) == KHAOZ_OK);
    REQUIRE(khaoz_gpu_commands_begin(owner, commands, nullptr) == KHAOZ_OK);
    for (const auto set : sets)
        REQUIRE(khaoz_gpu_commands_set_graphics_resource_set(owner, commands, set, 0, 0, nullptr) == KHAOZ_OK);
    REQUIRE(khaoz_gpu_commands_end(owner, commands, nullptr) == KHAOZ_OK);
    return commands;
}

} // namespace

TEST_SUITE("GpuDescriptorRetirement") {
    TEST_CASE("RevokedPipelineRetiresWithItsRecording") {
        using namespace khaoz::vulkan;
        using khaoz::gpu::registry;
        retirement_device device;
        const auto owner = device_for(device.id);
        khaoz_gpu_handle commands{};
        REQUIRE(khaoz_gpu_commands_create(device.id, &commands, nullptr) == KHAOZ_OK);
        REQUIRE(khaoz_gpu_commands_begin(device.id, commands, nullptr) == KHAOZ_OK);
        khaoz_gpu_handle pipeline{};
        std::weak_ptr<graphics_pipeline> retained;
        {
            const auto layout = owner->pipeline_layouts.get_or_create({});
            const auto request = info<VkGraphicsPipelineCreateInfo>(VK_STRUCTURE_TYPE_GRAPHICS_PIPELINE_CREATE_INFO);
            const auto value =
                std::make_shared<graphics_pipeline>(owner->api, owner->handle, layout, VK_NULL_HANDLE, request);
            pipeline = registry().add(device.id, KHAOZ_GPU_KIND_GRAPHICS_PIPELINE, value);
            retained = value;
            REQUIRE(khaoz_gpu_commands_set_pipeline(device.id, commands, pipeline, nullptr) == KHAOZ_OK);
            const auto replacement =
                std::make_shared<graphics_pipeline>(owner->api, owner->handle, layout, VK_NULL_HANDLE, request);
            const auto replacement_id = registry().add(device.id, KHAOZ_GPU_KIND_GRAPHICS_PIPELINE, replacement);
            REQUIRE(khaoz_gpu_commands_set_pipeline(device.id, commands, replacement_id, nullptr) == KHAOZ_OK);
        }
        REQUIRE(khaoz_gpu_commands_end(device.id, commands, nullptr) == KHAOZ_OK);
        REQUIRE(khaoz_gpu_resource_destroy(device.id, pipeline, nullptr) == KHAOZ_OK);
        CHECK_FALSE(retained.expired());
        CHECK(device.driver.pipelines_live[0]);
        REQUIRE(khaoz_gpu_submit(device.id, commands, nullptr, 0, nullptr) == KHAOZ_OK);
        uint32_t completed{};
        REQUIRE(khaoz_gpu_device_wait(device.id, 0, &completed, nullptr) == KHAOZ_OK);
        CHECK(completed == 0);
        CHECK_FALSE(retained.expired());
        CHECK(device.driver.pipelines_live[0]);

        device.driver.completed = 1;
        REQUIRE(khaoz_gpu_device_wait(device.id, forever, &completed, nullptr) == KHAOZ_OK);
        CHECK(completed == 1);
        CHECK(retained.expired());
        CHECK_FALSE(device.driver.pipelines_live[0]);
    }

    TEST_CASE("DescriptorSetAndResourcesRetireWithRecording") {
        using namespace khaoz::vulkan;
        using khaoz::gpu::registry;

        retirement_device device;
        const sampler_binding binding(device.id);
        std::weak_ptr<sampler> lease = registry().get<sampler>(device.id, binding.sampler_id, KHAOZ_GPU_KIND_SAMPLER);
        khaoz_gpu_handle set_id{};
        REQUIRE(binding.allocate(device.id, set_id) == KHAOZ_OK);
        std::weak_ptr<resource_set> retained =
            registry().get<resource_set>(device.id, set_id, KHAOZ_GPU_KIND_RESOURCE_SET);
        const sampler_binding second(device.id);
        khaoz_gpu_handle replacement{};
        REQUIRE(second.allocate(device.id, replacement) == KHAOZ_OK);
        const auto commands = record_sets(device, {set_id, replacement});
        for (const auto handle : {binding.layout, binding.sampler_id, set_id})
            REQUIRE(khaoz_gpu_resource_destroy(device.id, handle, nullptr) == KHAOZ_OK);
        CHECK_FALSE(retained.expired());
        CHECK_FALSE(lease.expired());
        REQUIRE(khaoz_gpu_submit(device.id, commands, nullptr, 0, nullptr) == KHAOZ_OK);
        uint32_t completed{};
        REQUIRE(khaoz_gpu_device_wait(device.id, 1u, &completed, nullptr) == KHAOZ_OK);
        CHECK(completed == 0);
        CHECK_FALSE(retained.expired());
        CHECK_FALSE(lease.expired());
        CHECK(device.driver.live_sets == 2u);

        device.driver.completed = 1;
        REQUIRE(khaoz_gpu_device_wait(device.id, 1u, &completed, nullptr) == KHAOZ_OK);
        CHECK(completed == 1);
        CHECK(retained.expired());
        CHECK(lease.expired());
        CHECK(device.driver.live_sets == 1u);
    }

    TEST_CASE("RetiringASetLeavesQueueOperationsAvailable") {
        bool allocate_again{};
        SUBCASE("explicit disposal retries the free") {}
        SUBCASE("continued allocation retries the free") { allocate_again = true; }

        retirement_device device;
        auto& driver = device.driver;
        const sampler_binding binding(device.id);
        khaoz_gpu_handle set{};
        REQUIRE(binding.allocate(device.id, set) == KHAOZ_OK);
        const auto first = record_sets(device, {set});
        const auto next = record_sets(device, {});
        khaoz_gpu_handle fence{};
        REQUIRE(khaoz_gpu_fence_create(device.id, &fence, nullptr) == KHAOZ_OK);
        REQUIRE(khaoz_gpu_submit(device.id, first, &fence, 1, nullptr) == KHAOZ_OK);
        REQUIRE(khaoz_gpu_resource_destroy(device.id, set, nullptr) == KHAOZ_OK);

        driver.hold_allocation = true;
        khaoz_gpu_handle creating_set{};
        khaoz_status creation{};
        std::thread creating([&] {
            creation = binding.allocate(device.id, creating_set);
            std::lock_guard lock(driver.gate);
            driver.allocation_finished = true;
            driver.changed.notify_all();
        });
        {
            std::unique_lock lock(driver.gate);
            driver.changed.wait(lock, [&] { return driver.allocation_parked || driver.allocation_finished; });
        }

        driver.completed = 1;
        const auto submitted = khaoz_gpu_submit(device.id, next, nullptr, 0, nullptr);
        uint32_t signaled{};
        const auto polled = khaoz_gpu_fence_signaled(device.id, fence, &signaled, nullptr);
        bool finished_while_parked{};
        {
            std::lock_guard lock(driver.gate);
            finished_while_parked = driver.allocation_parked && !driver.allocation_finished;
            driver.hold_allocation = false;
            driver.changed.notify_all();
        }
        creating.join();
        CHECK(finished_while_parked);
        CHECK(creation == KHAOZ_OK);
        CHECK(submitted == KHAOZ_OK);
        CHECK(polled == KHAOZ_OK);
        CHECK(signaled == 1);
        CHECK(driver.live_sets == 2u);
        if (allocate_again) {
            khaoz_gpu_handle later_set{};
            REQUIRE(binding.allocate(device.id, later_set) == KHAOZ_OK);
            CHECK(driver.live_sets == 2u);
        } else {
            REQUIRE(khaoz_gpu_resource_destroy(device.id, fence, nullptr) == KHAOZ_OK);
            CHECK(driver.live_sets == 1u);
        }
    }

    TEST_CASE("ZeroTimeoutDrainReturnsWhileDescriptorFreeIsParked") {
        retirement_device device;
        auto& driver = device.driver;
        const sampler_binding binding(device.id);
        khaoz_gpu_handle set{};
        REQUIRE(binding.allocate(device.id, set) == KHAOZ_OK);
        const auto first = record_sets(device, {set});
        const auto next = record_sets(device, {});
        REQUIRE(khaoz_gpu_submit(device.id, first, nullptr, 0, nullptr) == KHAOZ_OK);
        REQUIRE(khaoz_gpu_resource_destroy(device.id, set, nullptr) == KHAOZ_OK);
        driver.completed = 1;
        driver.held_free = &driver.sets[0];
        khaoz_status submitted{};
        std::thread submitter([&] { submitted = khaoz_gpu_submit(device.id, next, nullptr, 0, nullptr); });
        {
            std::unique_lock lock(driver.gate);
            driver.changed.wait(lock, [&] { return driver.free_parked; });
        }

        driver.completed = 2;
        uint32_t completed{};
        const auto drained = khaoz_gpu_device_wait(device.id, 0, &completed, nullptr);
        CHECK(driver.live_sets == 1u);
        {
            std::lock_guard lock(driver.gate);
            driver.held_free = VK_NULL_HANDLE;
            driver.changed.notify_all();
        }
        submitter.join();
        CHECK(submitted == KHAOZ_OK);
        CHECK(drained == KHAOZ_OK);
        CHECK(completed == 1);
        CHECK(driver.live_sets == 0u);
    }

    TEST_CASE("DrainRetiresOnlyItsWaitedSubmissionCutoff") {
        retirement_device device;
        auto& driver = device.driver;
        const sampler_binding binding(device.id);
        khaoz_gpu_handle first_set{};
        khaoz_gpu_handle later_set{};
        REQUIRE(binding.allocate(device.id, first_set) == KHAOZ_OK);
        REQUIRE(binding.allocate(device.id, later_set) == KHAOZ_OK);
        const auto first = record_sets(device, {first_set});
        const auto later = record_sets(device, {later_set});
        khaoz_gpu_handle later_fence{};
        REQUIRE(khaoz_gpu_fence_create(device.id, &later_fence, nullptr) == KHAOZ_OK);
        REQUIRE(khaoz_gpu_submit(device.id, first, nullptr, 0, nullptr) == KHAOZ_OK);
        REQUIRE(khaoz_gpu_resource_destroy(device.id, first_set, nullptr) == KHAOZ_OK);
        driver.held_wait = 1;
        driver.held_free = &driver.sets[1];
        khaoz_status status{};
        uint32_t completed{};
        std::thread drain([&] { status = khaoz_gpu_device_wait(device.id, forever, &completed, nullptr); });
        {
            std::unique_lock lock(driver.gate);
            driver.changed.wait(lock, [&] { return driver.wait_parked; });
        }
        const auto submitted = khaoz_gpu_submit(device.id, later, &later_fence, 1, nullptr);
        const auto removed = khaoz_gpu_resource_destroy(device.id, later_set, nullptr);
        driver.completed = 2;
        uint32_t signaled{};
        const auto polled = khaoz_gpu_fence_signaled(device.id, later_fence, &signaled, nullptr);
        {
            std::lock_guard lock(driver.gate);
            driver.held_wait = 0;
            driver.changed.notify_all();
        }
        drain.join();
        CHECK(submitted == KHAOZ_OK);
        CHECK(removed == KHAOZ_OK);
        CHECK(polled == KHAOZ_OK);
        CHECK(signaled == 1);
        CHECK(status == KHAOZ_OK);
        CHECK(completed == 1);
        CHECK(driver.live_sets == 1u);
        {
            std::lock_guard lock(driver.gate);
            CHECK_FALSE(driver.free_parked);
            driver.held_free = VK_NULL_HANDLE;
            driver.changed.notify_all();
        }
        REQUIRE(khaoz_gpu_device_wait(device.id, forever, &completed, nullptr) == KHAOZ_OK);
        CHECK(completed == 1);
        CHECK(driver.live_sets == 0u);
    }

    TEST_CASE("FiniteDrainCompletesSetupWhileAStateOnlyOperationHoldsTheDevice") {
        using khaoz::gpu::mutex_test_access;
        retirement_device device;
        auto& driver = device.driver;
        const auto owner = khaoz::vulkan::device_for(device.id);
        {
            std::unique_lock state(owner->mutex);
            owner->record_texture_setup(state, [](auto&) {});
        }
        khaoz_gpu_handle commands{};
        REQUIRE(khaoz_gpu_commands_create(device.id, &commands, nullptr) == KHAOZ_OK);
        driver.hold_submit = true;
        khaoz_status status{};
        uint32_t completed{};
        std::thread drain([&] {
            submit_fixture = &driver;
            status = khaoz_gpu_device_wait(device.id, 0, &completed, nullptr);
            mutex_test_access::complete(owner->mutex);
        });
        {
            std::unique_lock lock(driver.gate);
            driver.changed.wait(lock, [&] { return driver.submit_parked; });
            driver.hold_command_pool = true;
        }
        khaoz_status state_status{};
        std::thread state_only([&] { state_status = khaoz_gpu_commands_begin(device.id, commands, nullptr); });
        {
            std::unique_lock lock(driver.gate);
            driver.changed.wait(lock, [&] { return driver.command_pool_parked; });
            mutex_test_access::arm(owner->mutex);
            driver.completed = 1;
            driver.hold_submit = false;
            driver.changed.notify_all();
        }
        const auto outcome = mutex_test_access::outcome(owner->mutex);
        {
            std::lock_guard lock(driver.gate);
            driver.hold_command_pool = false;
            driver.changed.notify_all();
        }
        state_only.join();
        drain.join();
        mutex_test_access::disarm(owner->mutex);

        CHECK(outcome == mutex_test_access::event::complete);
        CHECK(state_status == KHAOZ_OK);
        CHECK(status == KHAOZ_OK);
        CHECK(completed == 1);
    }

    TEST_CASE("TimedDrainReturnsWhileALaterSubmitHoldsTheDevice") {
        retirement_device device;
        auto& driver = device.driver;
        const sampler_binding binding(device.id);
        khaoz_gpu_handle set{};
        REQUIRE(binding.allocate(device.id, set) == KHAOZ_OK);
        const auto first = record_sets(device, {set});
        const auto later = record_sets(device, {});
        REQUIRE(khaoz_gpu_submit(device.id, first, nullptr, 0, nullptr) == KHAOZ_OK);
        REQUIRE(khaoz_gpu_resource_destroy(device.id, set, nullptr) == KHAOZ_OK);

        driver.held_wait = 1;
        khaoz_status status{};
        uint32_t completed{};
        std::thread drain([&] { status = khaoz_gpu_device_wait(device.id, 1u, &completed, nullptr); });
        {
            std::unique_lock lock(driver.gate);
            driver.changed.wait(lock, [&] { return driver.wait_parked; });
            driver.hold_submit = true;
        }
        khaoz_status submitted{};
        std::thread submitter([&] {
            submit_fixture = &driver;
            submitted = khaoz_gpu_submit(device.id, later, nullptr, 0, nullptr);
        });
        {
            std::unique_lock lock(driver.gate);
            driver.changed.wait(lock, [&] { return driver.submit_parked; });
            driver.completed = 1;
            driver.held_wait = 0;
            driver.changed.notify_all();
        }
        drain.join();
        CHECK(driver.live_sets == 0u);
        {
            std::lock_guard lock(driver.gate);
            driver.hold_submit = false;
            driver.changed.notify_all();
        }
        submitter.join();
        CHECK(status == KHAOZ_OK);
        CHECK(completed == 1);
        CHECK(submitted == KHAOZ_OK);
    }
}
