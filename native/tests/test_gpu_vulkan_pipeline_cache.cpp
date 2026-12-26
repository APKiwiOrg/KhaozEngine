#include "gpu/vulkan/pipeline_cache.hpp"

#include "gpu/abi.hpp"
#include "gpu_window_driver.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <vector>

namespace {

using namespace khaoz::gpu;
using khaoz::gpu::test::window_token;
using khaoz::vulkan::pipeline_cache;

struct cache_driver {
    std::vector<std::vector<uint8_t>> seeds;
    std::vector<uint8_t> data{1, 2, 3, 4};
    VkResult next_create{VK_SUCCESS};
    bool grow_before_copy{};
    static inline cache_driver* active{};

    cache_driver() {
        active = this;
        api.vkCreatePipelineCache = create;
        api.vkDestroyPipelineCache = [](VkDevice, VkPipelineCache, const VkAllocationCallbacks*) {};
        api.vkGetPipelineCacheData = read;
    }
    ~cache_driver() { active = nullptr; }
    cache_driver(const cache_driver&) = delete;
    cache_driver& operator=(const cache_driver&) = delete;

    static VKAPI_ATTR VkResult VKAPI_CALL create(VkDevice, const VkPipelineCacheCreateInfo* desc,
                                                 const VkAllocationCallbacks*, VkPipelineCache* out) {
        const auto* bytes = static_cast<const uint8_t*>(desc->pInitialData);
        active->seeds.emplace_back(bytes, bytes + desc->initialDataSize);
        const auto result = std::exchange(active->next_create, VK_SUCCESS);
        if (result == VK_SUCCESS)
            *out = window_token<VkPipelineCache>(700 + active->seeds.size());
        return result;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL read(VkDevice, VkPipelineCache, size_t* size, void* out) {
        auto& data = active->data;
        if (out == nullptr) {
            *size = data.size();
            return VK_SUCCESS;
        }
        if (std::exchange(active->grow_before_copy, false))
            data.push_back(5);
        const auto copied = std::min(*size, data.size());
        std::copy_n(data.begin(), copied, static_cast<uint8_t*>(out));
        *size = copied;
        return copied < data.size() ? VK_INCOMPLETE : VK_SUCCESS;
    }

    VolkDeviceTable api{};
    const VkDevice device{window_token<VkDevice>(3)};
    pipeline_cache cache{api, device};
};

} // namespace

TEST_SUITE("GpuVulkanPipelineCache") {
    TEST_CASE("PipelineCacheServesItsSeedToEveryPipelineAndTakesNoSecondOne") {
        cache_driver driver;
        const std::array<uint8_t, 3> seed{7, 8, 9};
        driver.cache.seed(seed);
        const auto shared = driver.cache.get_or_create();
        CHECK(shared != VK_NULL_HANDLE);
        CHECK(driver.cache.get_or_create() == shared);
        CHECK(driver.seeds == std::vector<std::vector<uint8_t>>{{7, 8, 9}});
        khaoz_gpu_refusal refusal{};
        CHECK(call(&refusal, [&] { driver.cache.seed(seed); }) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_DEVICE_STATE);
        CHECK(driver.seeds.size() == 1);
    }

    TEST_CASE("PipelineCacheRefusedSeedLeavesAnEmptyCacheForTheFirstPipeline") {
        cache_driver driver;
        const std::array<uint8_t, 3> seed{7, 8, 9};
        driver.next_create = VK_ERROR_INITIALIZATION_FAILED;
        khaoz_gpu_refusal refusal{};
        CHECK(call(&refusal, [&] { driver.cache.seed(seed); }) == KHAOZ_ERROR_INTERNAL);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_PIPELINE_CACHE_SEED);
        CHECK(refusal.driver_result == VK_ERROR_INITIALIZATION_FAILED);
        CHECK(driver.cache.get_or_create() != VK_NULL_HANDLE);
        CHECK(driver.seeds.back().empty());
    }

    TEST_CASE("PipelineCacheReadWritesTheWholeCacheOrNothing") {
        cache_driver driver;
        std::array<uint8_t, 5> bytes{};
        CHECK(driver.cache.read(bytes).required == 0);
        static_cast<void>(driver.cache.get_or_create());

        const auto probed = driver.cache.read({});
        CHECK(probed.required == 4);
        CHECK(probed.written == 0);
        const auto whole = driver.cache.read(bytes);
        CHECK(whole.written == 4);
        CHECK(std::ranges::equal(std::span{bytes}.first(4), driver.data));

        driver.grow_before_copy = true;
        const auto outgrown = driver.cache.read(std::span{bytes}.first(4));
        CHECK(outgrown.required == 5);
        CHECK(outgrown.written == 0);
    }
}
