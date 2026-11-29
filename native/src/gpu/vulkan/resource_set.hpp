#pragma once

#include "descriptor_pools.hpp"

#include <variant>

namespace khaoz::vulkan {

class buffer;
class device;
class sampler;
class texture;

struct bound_buffer {
    std::shared_ptr<buffer> target;
    uint32_t offset;
    uint32_t size;
};

using descriptor_resource = std::variant<bound_buffer, std::shared_ptr<texture>, std::shared_ptr<sampler>>;

class resource_set {
  public:
    resource_set(device& owner, std::shared_ptr<const resource_layout> set_layout,
                 std::vector<descriptor_resource> bindings);
    ~resource_set();
    resource_set(const resource_set&) = delete;
    resource_set& operator=(const resource_set&) = delete;

    const std::shared_ptr<const resource_layout> layout;
    const std::vector<descriptor_resource> resources;
    VkDescriptorSet handle() const { return allocation_->set; }

  private:
    device& owner_;
    std::unique_ptr<descriptor_allocation> allocation_;
};

} // namespace khaoz::vulkan
