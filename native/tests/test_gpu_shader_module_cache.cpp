#include <doctest/doctest.h>

#include "gpu/vulkan/shader_module_cache.hpp"

#include <array>

struct VkShaderModule_T {};

struct VkDevice_T {
    std::array<VkShaderModule_T, 4> modules;
    size_t next{};
};

namespace {

VKAPI_ATTR VkResult VKAPI_CALL create_module(VkDevice device, const VkShaderModuleCreateInfo*,
                                             const VkAllocationCallbacks*, VkShaderModule* module) {
    *module = &device->modules.at(device->next++);
    return VK_SUCCESS;
}

VKAPI_ATTR void VKAPI_CALL destroy_module(VkDevice, VkShaderModule, const VkAllocationCallbacks*) {}

} // namespace

TEST_SUITE("GpuAbi") {
    TEST_CASE("ShaderModuleCacheUsesBytesEntryAndPrecision") {
        using namespace khaoz::vulkan;
        VolkDeviceTable api{};
        api.vkCreateShaderModule = create_module;
        api.vkDestroyShaderModule = destroy_module;
        VkDevice_T tokens{};
        const VkDevice device = &tokens;
        shader_module_cache cache(api, device);

        const shader_code code{{0x07230203u, 0x00010000u}, "first", false};
        const auto original = cache.get_or_create(code);
        CHECK(cache.get_or_create(code) == original);
        CHECK(cache.get_or_create({code.words, "other", false}) != original);
        CHECK(cache.get_or_create({code.words, code.entry_point, true}) != original);
        CHECK(cache.get_or_create({{0x07230203u, 0x00010300u}, code.entry_point, false}) != original);
    }
}
