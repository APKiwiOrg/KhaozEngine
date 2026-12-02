#pragma once

#include <vulkan/vulkan.h>

#include <vector>

namespace khaoz::gpu::test {

class portability_profile {
  public:
    void request();
    void begin_instance();
    void apply(VkPhysicalDeviceProperties& properties) const;
    void apply(VkPhysicalDeviceProperties2& properties) const;
    void apply(VkPhysicalDevice device, VkPhysicalDeviceFeatures2& features) const;
    VkResult extensions(PFN_vkEnumerateDeviceExtensionProperties query, VkPhysicalDevice device, const char* layer,
                        uint32_t* count, VkExtensionProperties* entries);
    VkResult create_device(PFN_vkCreateDevice create, VkPhysicalDevice physical, const VkDeviceCreateInfo* desc,
                           const VkAllocationCallbacks* allocator, VkDevice* result) const;

  private:
    bool requested_{};
    bool active_{};
    std::vector<VkPhysicalDevice> injected_;
};

} // namespace khaoz::gpu::test
