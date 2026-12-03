#pragma once

#include <vulkan/vulkan.h>

#include <atomic>
#include <optional>
#include <vector>

namespace khaoz::gpu::test {

class portability_profile {
  public:
    void request();
    void request_bias(bool supported);
    void begin_instance();
    void apply(VkPhysicalDeviceProperties& properties) const;
    void apply(VkPhysicalDeviceProperties2& properties) const;
    void apply(VkPhysicalDevice device, VkPhysicalDeviceFeatures2& features);
    VkResult extensions(PFN_vkEnumerateDeviceExtensionProperties query, VkPhysicalDevice device, const char* layer,
                        uint32_t* count, VkExtensionProperties* entries);
    VkResult create_device(PFN_vkCreateDevice create, VkPhysicalDevice physical, const VkDeviceCreateInfo* desc,
                           const VkAllocationCallbacks* allocator, VkDevice* result);
    VkSamplerCreateInfo observe_sampler(const VkSamplerCreateInfo& desc) noexcept;
    float sampler_bias() const noexcept { return sampler_bias_.load(); }

  private:
    bool requested_{};
    bool active_{};
    struct adapter_profile {
        VkPhysicalDevice device;
        bool injected;
        VkBool32 driver_bias{};
    };

    VkBool32 advertised_bias(const adapter_profile& adapter) const noexcept;
    std::optional<bool> next_bias_;
    std::optional<bool> bias_;
    std::vector<adapter_profile> adapters_;
    std::atomic_bool forward_bias_{true};
    std::atomic<float> sampler_bias_{};
};

} // namespace khaoz::gpu::test
