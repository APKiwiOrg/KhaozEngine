#pragma once

#include "loader.hpp"
#include "memory.hpp"
#include "validation.hpp"

#include <deque>
#include <memory>
#include <span>

namespace khaoz::vulkan {

struct adapter {
    VkPhysicalDevice handle{};
    VkPhysicalDeviceProperties properties{};
    uint32_t queue_family{};
    bool llvmpipe{};
    bool portability_subset{};
};

class device;

class recording {
  public:
    explicit recording(const device& owner);
    ~recording();
    recording(const recording&) = delete;
    recording& operator=(const recording&) = delete;

    void end();
    void copy(const std::shared_ptr<buffer>& source, uint32_t source_offset, const std::shared_ptr<buffer>& target,
              uint32_t target_offset, uint32_t length);
    void upload(const std::shared_ptr<buffer>& target, uint32_t offset, const void* data, uint32_t length);

    VkCommandBuffer commands{};
    std::vector<std::shared_ptr<buffer>> buffers;

  private:
    const device& owner_;
    std::shared_ptr<buffer> upload_chunk_;
    uint32_t upload_offset_{};
    VkCommandPool pool_{};
};

struct command_list {
    std::shared_ptr<recording> active;
    bool sealed{};
};

struct fence {
    uint64_t completion{};
};

class device {
  public:
    device() = default;
    ~device();
    device(const device&) = delete;
    device& operator=(const device&) = delete;

    void open(const khaoz_gpu_device_desc& desc);
    khaoz_gpu_device_info describe() const;
    void require_live() const;
    bool is_lost() const { return lost_; }
    void queue_check(VkResult result, const char* message);
    uint64_t submit(const std::shared_ptr<recording>& work);
    uint64_t poll();
    bool wait(uint64_t timeout_ns);
    void close();
    uint32_t release() noexcept;

    VolkDeviceTable api{};
    VkDevice handle{};
    VmaAllocator allocator{};
    adapter physical{};

  private:
    void create_instance(bool enable_validation);
    void select_adapter(const char* name);
    void create_device();
    void collect(uint64_t through);

    loader module_;
    PFN_vkGetInstanceProcAddr get_instance_proc_{};
    VolkInstanceTable instance_api_{};
    VkInstance instance_{};
    validation validation_;
    VkQueue queue_{};
    VkSemaphore timeline_{};
    uint64_t submitted_{};
    uint64_t completed_{};
    std::deque<std::shared_ptr<recording>> pending_;
    bool lost_{};
};

} // namespace khaoz::vulkan
