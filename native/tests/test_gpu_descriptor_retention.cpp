#include <doctest/doctest.h>

#include "gpu/vulkan/dispatch.hpp"
#include "gpu/vulkan/resource_set.hpp"
#include "gpu/vulkan/sampler.hpp"

struct VkDescriptorSetLayout_T {};
struct VkDescriptorPool_T {};
struct VkDescriptorSet_T {};
struct VkSampler_T {};
struct VkCommandPool_T {};
struct VkCommandBuffer_T {};

struct VkDevice_T {
    VkDescriptorSetLayout_T layout;
    VkDescriptorPool_T pool;
    VkDescriptorSet_T set;
    VkSampler_T sampler;
    VkCommandPool_T command_pool;
    VkCommandBuffer_T commands;
    bool complete{};
    bool descriptor_live{};
};

namespace {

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
    device->descriptor_live = true;
    *out = &device->set;
    return VK_SUCCESS;
}

VKAPI_ATTR VkResult VKAPI_CALL free_set(VkDevice device, VkDescriptorPool, uint32_t, const VkDescriptorSet*) {
    device->descriptor_live = false;
    return VK_SUCCESS;
}

VKAPI_ATTR void VKAPI_CALL write_set(VkDevice, uint32_t, const VkWriteDescriptorSet*, uint32_t,
                                     const VkCopyDescriptorSet*) {}

VKAPI_ATTR VkResult VKAPI_CALL allocate_commands(VkDevice device, const VkCommandBufferAllocateInfo*,
                                                 VkCommandBuffer* out) {
    *out = &device->commands;
    return VK_SUCCESS;
}

VKAPI_ATTR VkResult VKAPI_CALL begin_commands(VkCommandBuffer, const VkCommandBufferBeginInfo*) { return VK_SUCCESS; }
VKAPI_ATTR VkResult VKAPI_CALL end_commands(VkCommandBuffer) { return VK_SUCCESS; }
VKAPI_ATTR VkResult VKAPI_CALL submit_commands(VkQueue, uint32_t, const VkSubmitInfo2*, VkFence) { return VK_SUCCESS; }

VKAPI_ATTR VkResult VKAPI_CALL semaphore_value(VkDevice device, VkSemaphore, uint64_t* out) {
    *out = device->complete ? 1u : 0u;
    return VK_SUCCESS;
}

VKAPI_ATTR VkResult VKAPI_CALL wait_semaphore(VkDevice device, const VkSemaphoreWaitInfo*, uint64_t) {
    return device->complete ? VK_SUCCESS : VK_TIMEOUT;
}

VKAPI_ATTR VkResult VKAPI_CALL wait_idle(VkDevice device) {
    device->complete = true;
    return VK_SUCCESS;
}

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
        api.vkCreateCommandPool = create<VkCommandPool, VkCommandPoolCreateInfo, &VkDevice_T::command_pool>;
        api.vkDestroyCommandPool = destroy<VkCommandPool>;
        api.vkAllocateCommandBuffers = allocate_commands;
        api.vkBeginCommandBuffer = begin_commands;
        api.vkEndCommandBuffer = end_commands;
        api.vkQueueSubmit2 = submit_commands;
        api.vkGetSemaphoreCounterValue = semaphore_value;
        api.vkWaitSemaphores = wait_semaphore;
        api.vkDeviceWaitIdle = wait_idle;
        api.vkDestroyDevice = destroy_device;
        id = khaoz::gpu::registry().add(0, KHAOZ_GPU_KIND_DEVICE, owner);
        owner->bind_token(id);
    }

    ~retirement_device() { khaoz_gpu_device_destroy(id, nullptr); }
    retirement_device(const retirement_device&) = delete;
    retirement_device& operator=(const retirement_device&) = delete;

    VkDevice_T driver{};
    khaoz_gpu_handle id{};
};

} // namespace

TEST_SUITE("GpuDescriptorRetirement") {
    TEST_CASE("DescriptorSetAndResourcesRetireWithRecording") {
        using namespace khaoz::vulkan;
        using khaoz::gpu::abi_u32;
        using khaoz::gpu::registry;

        retirement_device device;
        const khaoz_gpu_sampler_desc sampler_desc{sizeof(sampler_desc),
                                                  KHAOZ_GPU_DESCRIPTOR_VERSION,
                                                  abi_u32(KHAOZ_GPU_FILTER_POINT),
                                                  abi_u32(KHAOZ_GPU_ADDRESS_CLAMP),
                                                  abi_u32(KHAOZ_GPU_ADDRESS_CLAMP),
                                                  abi_u32(KHAOZ_GPU_ADDRESS_CLAMP),
                                                  0,
                                                  0};
        khaoz_gpu_handle sampler_id{};
        REQUIRE(khaoz_gpu_sampler_create(device.id, &sampler_desc, &sampler_id, nullptr) == KHAOZ_OK);
        std::weak_ptr<sampler> lease = registry().get<sampler>(device.id, sampler_id, KHAOZ_GPU_KIND_SAMPLER);

        const khaoz_gpu_resource_layout_element element{sizeof(element), KHAOZ_GPU_DESCRIPTOR_VERSION,
                                                        abi_u32(KHAOZ_GPU_RESOURCE_SAMPLER),
                                                        abi_u32(KHAOZ_GPU_SHADER_FRAGMENT), 0};
        const khaoz_gpu_resource_layout_desc layout_desc{sizeof(layout_desc), KHAOZ_GPU_DESCRIPTOR_VERSION, &element,
                                                         1};
        khaoz_gpu_handle layout{};
        REQUIRE(khaoz_gpu_resource_layout_create(device.id, &layout_desc, &layout, nullptr) == KHAOZ_OK);
        const khaoz_gpu_resource_binding binding{sizeof(binding), KHAOZ_GPU_DESCRIPTOR_VERSION, sampler_id, 0, 0};
        const khaoz_gpu_resource_set_desc set_desc{sizeof(set_desc), KHAOZ_GPU_DESCRIPTOR_VERSION, layout, &binding, 1};
        khaoz_gpu_handle set_id{};
        REQUIRE(khaoz_gpu_resource_set_create(device.id, &set_desc, &set_id, nullptr) == KHAOZ_OK);

        khaoz_gpu_handle commands{};
        REQUIRE(khaoz_gpu_commands_create(device.id, &commands, nullptr) == KHAOZ_OK);
        REQUIRE(khaoz_gpu_commands_begin(device.id, commands, nullptr) == KHAOZ_OK);
        std::weak_ptr<resource_set> retained;
        {
            const auto set = registry().get<resource_set>(device.id, set_id, KHAOZ_GPU_KIND_RESOURCE_SET);
            retained = set;
            commands_for(device.id, commands)->active->retain(set);
        }
        REQUIRE(khaoz_gpu_commands_end(device.id, commands, nullptr) == KHAOZ_OK);
        REQUIRE(khaoz_gpu_submit(device.id, commands, nullptr, 0, nullptr) == KHAOZ_OK);

        for (const auto handle : {layout, sampler_id, set_id, commands})
            REQUIRE(khaoz_gpu_resource_destroy(device.id, handle, nullptr) == KHAOZ_OK);
        uint32_t completed{};
        REQUIRE(khaoz_gpu_device_wait(device.id, 1u, &completed, nullptr) == KHAOZ_OK);
        CHECK(completed == 0);
        CHECK_FALSE(retained.expired());
        CHECK_FALSE(lease.expired());
        CHECK(device.driver.descriptor_live);

        device.driver.complete = true;
        REQUIRE(khaoz_gpu_device_wait(device.id, 1u, &completed, nullptr) == KHAOZ_OK);
        CHECK(completed == 1);
        CHECK(retained.expired());
        CHECK(lease.expired());
        CHECK_FALSE(device.driver.descriptor_live);
    }
}
