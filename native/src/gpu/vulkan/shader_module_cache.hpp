#pragma once

#include "vulkan.hpp"

#include <mutex>
#include <string>
#include <unordered_map>

namespace khaoz::vulkan {

struct shader_code {
    std::vector<uint32_t> words;
    std::string entry_point;
    bool precise;

    bool operator==(const shader_code&) const = default;
};

class shader_module_cache {
  public:
    shader_module_cache(const VolkDeviceTable& api, const VkDevice& handle) : api_(api), handle_(handle) {}
    ~shader_module_cache();

    VkShaderModule get_or_create(shader_code code);
    void clear() noexcept;

  private:
    struct code_hash {
        size_t operator()(const shader_code& code) const noexcept;
    };

    const VolkDeviceTable& api_;
    const VkDevice& handle_;
    std::mutex mutex_;
    std::unordered_map<shader_code, VkShaderModule, code_hash> modules_;
};

} // namespace khaoz::vulkan
