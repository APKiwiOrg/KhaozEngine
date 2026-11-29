#pragma once

#include "descriptor_pools.hpp"
#include "image_layout_tracker.hpp"
#include "loader.hpp"
#include "memory.hpp"
#include "recording_retirement.hpp"
#include "shader_module_cache.hpp"
#include "validation.hpp"

#include <array>
#include <condition_variable>
#include <cstddef>
#include <memory>
#include <mutex>
#include <span>

namespace khaoz::vulkan {

struct adapter {
    VkPhysicalDevice handle{};
    VkPhysicalDeviceProperties properties{};
    uint32_t queue_family{};
    bool llvmpipe{};
    bool portability_subset{};
    bool shader_float_controls{};
    std::array<uint8_t, 16> persistent_id{};
    const char* rejection{};
};

class device;
class texture;
struct texture_plane;

class recording {
  public:
    explicit recording(device& owner);
    ~recording();
    recording(const recording&) = delete;
    recording& operator=(const recording&) = delete;

    void end();
    void copy(const std::shared_ptr<buffer>& source, uint32_t source_offset, const std::shared_ptr<buffer>& target,
              uint32_t target_offset, uint32_t length);
    void upload(const std::shared_ptr<buffer>& target, uint32_t offset, const void* data, uint32_t length);

    void initialize(const std::shared_ptr<texture>& target);
    void retain(std::shared_ptr<const void> resource);
    void transition_texture(const texture& target, VkImageSubresourceRange range, image_use use);
    void upload_texture(const std::shared_ptr<texture>& target, texture_plane plane, VkOffset2D offset,
                        VkExtent2D extent, const void* data, uint32_t length);
    void retain_texture(const std::shared_ptr<texture>& resource);
    void copy_texture(const texture& source, texture_plane source_plane, const texture& target,
                      texture_plane target_plane, VkExtent2D extent);
    void recycle_uploads() noexcept;

    VkCommandBuffer commands{};
    std::vector<std::shared_ptr<buffer>> buffers;

  private:
    uint32_t stage(std::span<const std::byte> data, uint32_t alignment);
    void transfer_barrier();

    device& owner_;
    image_layout_tracker layouts_;
    std::vector<std::shared_ptr<buffer>> upload_chunks_;
    std::vector<std::shared_ptr<const void>> retained_resources_;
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
    void bind_token(khaoz_gpu_handle token) noexcept { token_ = token; }
    khaoz_gpu_device_info describe() const;
    void require_live() const;
    void require_open() const;
    bool is_closing() const { return closing_; }
    uint64_t completed() const { return completed_; }
    bool is_lost() const { return fault_ == VK_ERROR_DEVICE_LOST; }
    void queue_check(VkResult result, const char* message);
    uint64_t submit(const std::shared_ptr<recording>& work);
    recording& texture_setup();
    void flush_texture_setup();
    void require_image_support(const VkImageCreateInfo& image) const;
    std::shared_ptr<buffer> acquire_upload(uint32_t length);
    void recycle_upload(std::shared_ptr<buffer>& chunk) noexcept;
    uint64_t poll();
    bool drain(std::unique_lock<std::mutex>& lock, uint64_t timeout_ns);
    struct staging_map_wait {
        uint64_t last_use;
        uint32_t mode;
    };
    bool wait_for_map(std::unique_lock<std::mutex>& lock, staging_map_wait request);
    void close(std::unique_lock<std::mutex>& lock);
    void cancel_close() { closing_ = false; }
    void release() noexcept;
    void release_child(std::unique_lock<std::mutex>& lock, std::shared_ptr<const void> child);
    void report_driver_failure(const char* operation, VkResult result) noexcept;
    void deliver_validation() noexcept { validation_.deliver(); }

    template <class F> auto while_unlocked(std::unique_lock<std::mutex>& lock, F operation) {
        const unlocked_operation active{*this, lock};
        return operation();
    }

    std::mutex mutex;
    VolkDeviceTable api{};
    VkDevice handle{};
    shader_module_cache shader_modules{api, handle};
    resource_layout_cache descriptor_layouts{api, handle};
    descriptor_pools descriptors{api, handle};
    VmaAllocator allocator{};
    adapter physical{};
    bool sampler_anisotropy{};
    bool sampler_lod_bias{};

  private:
    class unlocked_operation {
      public:
        unlocked_operation(device& owner, std::unique_lock<std::mutex>& lock);
        ~unlocked_operation();
        unlocked_operation(const unlocked_operation&) = delete;
        unlocked_operation& operator=(const unlocked_operation&) = delete;

      private:
        device& owner_;
        std::unique_lock<std::mutex>& lock_;
    };

    void create_instance(uint32_t validation_mode);
    void select_adapter(const khaoz_gpu_device_desc& request);
    void create_device();
    uint64_t submit_recording(const std::shared_ptr<recording>& work);
    struct timeline_wait {
        uint64_t cutoff;
        uint64_t timeout_ns;
    };

    bool wait(std::unique_lock<std::mutex>& lock, uint64_t timeout_ns);
    bool wait_until(std::unique_lock<std::mutex>& lock, timeline_wait request);
    void retire_completed() noexcept;
    void publish_fault(VkResult result);

    loader module_;
    PFN_vkGetInstanceProcAddr get_instance_proc_{};
    VolkInstanceTable instance_api_{};
    VkInstance instance_{};
    validation validation_;
    VkQueue queue_{};
    VkSemaphore timeline_{};
    uint64_t submitted_{};
    uint64_t completed_{};
    uint64_t retired_{};
    recording_retirement::recordings pending_;
    recording_retirement retirement_;
    std::shared_ptr<recording> texture_setup_;
    bool texture_setup_sealed_{};
    std::array<std::shared_ptr<buffer>, 4> free_uploads_{};
    size_t free_upload_count_{};
    std::condition_variable operations_drained_;
    size_t active_operations_{};
    bool closing_{};
    khaoz_gpu_handle token_{};
    VkResult fault_{VK_SUCCESS};
};

} // namespace khaoz::vulkan
