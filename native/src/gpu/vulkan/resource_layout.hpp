#pragma once

#include "vulkan.hpp"

#include <array>
#include <compare>
#include <map>
#include <memory>
#include <mutex>

namespace khaoz::vulkan {

inline constexpr std::array descriptor_types{
    VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER, VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC,
    VK_DESCRIPTOR_TYPE_STORAGE_BUFFER, VK_DESCRIPTOR_TYPE_SAMPLED_IMAGE,
    VK_DESCRIPTOR_TYPE_SAMPLER,        VK_DESCRIPTOR_TYPE_STORAGE_IMAGE,
};

using descriptor_counts = std::array<uint32_t, descriptor_types.size()>;

struct layout_binding {
    VkDescriptorType type;
    VkShaderStageFlags stages;
    bool writable{};
    bool caller_offset{};

    auto operator<=>(const layout_binding&) const = default;
};

class resource_layout {
  public:
    resource_layout(const VolkDeviceTable& api, VkDevice device, std::vector<layout_binding> elements);
    ~resource_layout();
    resource_layout(const resource_layout&) = delete;
    resource_layout& operator=(const resource_layout&) = delete;

    const std::vector<layout_binding> bindings;
    const descriptor_counts counts;
    uint32_t dynamic_uniform_count() const noexcept { return counts[1]; }
    bool uses_storage() const noexcept { return counts[2] + counts[5] != 0; }
    bool writes_storage() const noexcept;
    uint32_t declared_dynamic_count() const noexcept;
    VkDescriptorSetLayout handle{};

  private:
    const VolkDeviceTable& api_;
    VkDevice device_;
};

class resource_layout_cache {
  public:
    resource_layout_cache(const VolkDeviceTable& api, const VkDevice& device) : api_(api), device_(device) {}
    std::shared_ptr<resource_layout> get_or_create(std::vector<layout_binding> bindings);
    void clear() noexcept;

  private:
    const VolkDeviceTable& api_;
    const VkDevice& device_;
    std::mutex mutex_;
    std::map<std::vector<layout_binding>, std::shared_ptr<resource_layout>> layouts_;
};

} // namespace khaoz::vulkan
