#include <doctest/doctest.h>

#include "gpu/vulkan/descriptor_pools.hpp"

#include <array>
#include <utility>

struct VkDescriptorSetLayout_T {};
struct VkDescriptorPool_T {};
struct VkDescriptorSet_T {};

namespace {

struct descriptor_driver {
    std::array<VkDescriptorSetLayout_T, 4> layouts;
    std::array<VkDescriptorPool_T, 16> pools;
    std::array<VkDescriptorSet_T, 16> sets;
    size_t next_layout{};
    size_t next_pool{};
    size_t next_set{};
    VkResult allocation_result{VK_SUCCESS};
    VkResult free_result{VK_SUCCESS};
};

thread_local descriptor_driver driver{};

VKAPI_ATTR void VKAPI_CALL layout_support(VkDevice, const VkDescriptorSetLayoutCreateInfo*,
                                          VkDescriptorSetLayoutSupport* support) {
    support->supported = VK_TRUE;
}

VKAPI_ATTR VkResult VKAPI_CALL create_layout(VkDevice, const VkDescriptorSetLayoutCreateInfo*,
                                             const VkAllocationCallbacks*, VkDescriptorSetLayout* result) {
    *result = &driver.layouts.at(driver.next_layout++);
    return VK_SUCCESS;
}

VKAPI_ATTR void VKAPI_CALL destroy_layout(VkDevice, VkDescriptorSetLayout, const VkAllocationCallbacks*) {}

VKAPI_ATTR VkResult VKAPI_CALL create_pool(VkDevice, const VkDescriptorPoolCreateInfo*, const VkAllocationCallbacks*,
                                           VkDescriptorPool* result) {
    *result = &driver.pools.at(driver.next_pool++);
    return VK_SUCCESS;
}

VKAPI_ATTR void VKAPI_CALL destroy_pool(VkDevice, VkDescriptorPool, const VkAllocationCallbacks*) {}

VKAPI_ATTR VkResult VKAPI_CALL allocate_set(VkDevice, const VkDescriptorSetAllocateInfo*, VkDescriptorSet* result) {
    const auto status = std::exchange(driver.allocation_result, VK_SUCCESS);
    if (status == VK_SUCCESS)
        *result = &driver.sets.at(driver.next_set++);
    return status;
}

VKAPI_ATTR VkResult VKAPI_CALL free_set(VkDevice, VkDescriptorPool, uint32_t, const VkDescriptorSet*) {
    return std::exchange(driver.free_result, VK_SUCCESS);
}

VolkDeviceTable descriptor_dispatch() {
    driver = {};
    VolkDeviceTable api{};
    api.vkGetDescriptorSetLayoutSupport = layout_support;
    api.vkCreateDescriptorSetLayout = create_layout;
    api.vkDestroyDescriptorSetLayout = destroy_layout;
    api.vkCreateDescriptorPool = create_pool;
    api.vkDestroyDescriptorPool = destroy_pool;
    api.vkAllocateDescriptorSets = allocate_set;
    api.vkFreeDescriptorSets = free_set;
    return api;
}

} // namespace

TEST_SUITE("GpuAbi") {
    TEST_CASE("DescriptorLayoutCacheUsesTypeAndStageVisibility") {
        using namespace khaoz::vulkan;
        const auto api = descriptor_dispatch();
        const VkDevice device{};
        resource_layout_cache cache(api, device);
        const auto vertex = cache.get_or_create({{VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER, VK_SHADER_STAGE_VERTEX_BIT}});
        const auto same = cache.get_or_create({{VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER, VK_SHADER_STAGE_VERTEX_BIT}});
        const auto fragment = cache.get_or_create({{VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER, VK_SHADER_STAGE_FRAGMENT_BIT}});
        const auto dynamic =
            cache.get_or_create({{VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC, VK_SHADER_STAGE_VERTEX_BIT}});

        CHECK(vertex->handle == same->handle);
        CHECK(vertex->handle != fragment->handle);
        CHECK(vertex->handle != dynamic->handle);
    }

    TEST_CASE("DescriptorPoolsBudgetTypesAndReuseReleasedSlots") {
        using namespace khaoz::vulkan;
        const auto api = descriptor_dispatch();
        const VkDevice device{};
        resource_layout uniform(api, device, {{VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER, VK_SHADER_STAGE_VERTEX_BIT}});
        resource_layout sampler(api, device, {{VK_DESCRIPTOR_TYPE_SAMPLER, VK_SHADER_STAGE_FRAGMENT_BIT}});
        descriptor_pools pools(api, device);
        auto first = pools.allocate(uniform);
        const auto distinct_type = pools.allocate(sampler);
        REQUIRE(first->pool_index != distinct_type->pool_index);

        for (auto i = 1; i < 8; ++i)
            CHECK(pools.allocate(uniform)->pool_index == first->pool_index);
        CHECK(pools.allocate(uniform)->pool_index == distinct_type->pool_index);

        const auto first_pool = first->pool_index;
        pools.free(std::move(first));
        CHECK(pools.allocate(uniform)->pool_index == first_pool);
    }

    TEST_CASE("DescriptorPoolRetriesExhaustionAndFragmentationWithoutSpendingBudget") {
        using namespace khaoz::vulkan;
        auto failure = VK_ERROR_OUT_OF_POOL_MEMORY;
        SUBCASE("depleted driver pool") { failure = VK_ERROR_OUT_OF_POOL_MEMORY; }
        SUBCASE("fragmented driver pool") { failure = VK_ERROR_FRAGMENTED_POOL; }
        const auto api = descriptor_dispatch();
        const VkDevice device{};
        resource_layout uniform(api, device, {{VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER, VK_SHADER_STAGE_VERTEX_BIT}});
        descriptor_pools pools(api, device);
        auto first = pools.allocate(uniform);

        driver.allocation_result = failure;
        const auto retry = pools.allocate(uniform);
        REQUIRE(retry->set != VK_NULL_HANDLE);
        CHECK(retry->pool_index != first->pool_index);

        const auto first_pool = first->pool_index;
        pools.free(std::move(first));
        for (auto i = 0; i < 8; ++i)
            CHECK(pools.allocate(uniform)->pool_index == first_pool);
        CHECK(pools.allocate(uniform)->pool_index == retry->pool_index);
    }

    TEST_CASE("DescriptorPoolPreservesBudgetAfterNonRetryableFailure") {
        using namespace khaoz::vulkan;
        using khaoz::gpu::abi_u32;
        const auto api = descriptor_dispatch();
        const VkDevice device{};
        resource_layout uniform(api, device, {{VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER, VK_SHADER_STAGE_VERTEX_BIT}});
        descriptor_pools pools(api, device);
        auto first = pools.allocate(uniform);

        driver.allocation_result = VK_ERROR_OUT_OF_HOST_MEMORY;
        try {
            static_cast<void>(pools.allocate(uniform));
            FAIL_CHECK("A nonretryable allocation failure was accepted");
        } catch (const khaoz::gpu::refusal_error& error) {
            CHECK(error.status == KHAOZ_ERROR_OUT_OF_MEMORY);
            CHECK(error.details.reason == abi_u32(KHAOZ_GPU_REASON_DESCRIPTOR_ALLOCATE));
            CHECK(error.details.driver_result == VK_ERROR_OUT_OF_HOST_MEMORY);
        }

        for (auto i = 1; i < 8; ++i)
            CHECK(pools.allocate(uniform)->pool_index == first->pool_index);
        CHECK(pools.allocate(uniform)->pool_index != first->pool_index);
    }

    TEST_CASE("DescriptorPoolKeepsFailedFreeCapacitySpent") {
        using namespace khaoz::vulkan;
        const auto api = descriptor_dispatch();
        const VkDevice device{};
        resource_layout uniform(api, device, {{VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER, VK_SHADER_STAGE_VERTEX_BIT}});
        descriptor_pools pools(api, device);
        auto stranded = pools.allocate(uniform);
        auto released = pools.allocate(uniform);

        driver.free_result = VK_ERROR_OUT_OF_HOST_MEMORY;
        const auto original_pool = stranded->pool_index;
        pools.free(std::move(stranded));
        pools.free(std::move(released));
        for (auto i = 0; i < 7; ++i)
            CHECK(pools.allocate(uniform)->pool_index == original_pool);
        CHECK(pools.allocate(uniform)->pool_index != original_pool);
    }
}
