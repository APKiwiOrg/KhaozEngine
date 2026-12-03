#pragma once

#include "descriptor_pools.hpp"
#include "framebuffer.hpp"
#include "geometry_bindings.hpp"
#include "gpu/backend_device.hpp"
#include "graphics_draw_state.hpp"
#include "graphics_pipeline.hpp"
#include "image_layout_tracker.hpp"
#include "loader.hpp"
#include "memory.hpp"
#include "shader_access_tracker.hpp"
#include "shader_module_cache.hpp"
#include "texture_map_lock.hpp"
#include "texture_support.hpp"
#include "uniform_frames.hpp"
#include "validation.hpp"

#include <array>
#include <atomic>
#include <condition_variable>
#include <cstddef>
#include <list>
#include <memory>
#include <mutex>
#include <optional>
#include <span>
#include <unordered_set>

namespace khaoz::vulkan {

struct adapter {
    VkPhysicalDevice handle{};
    VkPhysicalDeviceProperties properties{};
    uint32_t queue_family{};
    bool llvmpipe{};
    bool moltenvk{};
    bool portability_subset{};
    bool portability_sampler_lod_bias{};
    uint32_t vertex_stride_alignment{1};
    bool shader_float_controls{};
    std::array<uint8_t, 16> persistent_id{};
    const char* rejection{};
};

class device;
class texture;
class compute_pipeline;
struct texture_plane;

class recording {
  public:
    explicit recording(device& owner);
    ~recording();
    recording(const recording&) = delete;
    recording& operator=(const recording&) = delete;

    void end();
    void set_framebuffer(const std::shared_ptr<const framebuffer>& target, attachment_stores stores);
    void clear_color(const khaoz_gpu_color_clear_desc& clear);
    void clear_depth(float depth);
    void set_scissor(const khaoz_gpu_scissor_desc& scissor);
    void set_full_scissor();
    void set_pipeline(const std::shared_ptr<const graphics_pipeline>& pipeline);
    void set_graphics_resource_set(uint32_t slot, const std::shared_ptr<const resource_set>& set, uint32_t offset);
    void set_compute_pipeline(const std::shared_ptr<const compute_pipeline>& pipeline);
    void set_compute_resource_set(uint32_t slot, const std::shared_ptr<const resource_set>& set, uint32_t offset);
    void require_compute_pipeline(khaoz_gpu_handle subject) const;
    void dispatch_compute(const gpu::dispatch_groups& groups, uint32_t frame);
    void set_vertex_buffer(uint32_t slot, const std::shared_ptr<buffer>& resource, uint32_t offset);
    void set_index_buffer(const std::shared_ptr<buffer>& resource, VkIndexType format, uint32_t offset);
    void draw(const khaoz_gpu_draw_desc& draw);
    void draw_indexed(const khaoz_gpu_draw_indexed_desc& draw);
    void copy(const std::shared_ptr<buffer>& source, uint32_t source_offset, const std::shared_ptr<buffer>& target,
              uint32_t target_offset, uint32_t length);
    void upload(const std::shared_ptr<buffer>& target, uint32_t offset, const void* data, uint32_t length);
    void upload_all_uniform_frames(const std::shared_ptr<buffer>& target, uint32_t offset, const void* data,
                                   uint32_t length);

    void initialize(const std::shared_ptr<texture>& target);
    void retain(std::shared_ptr<const void> resource);
    void transition_texture(const texture& target, VkImageSubresourceRange range, image_use use);
    void upload_texture(const std::shared_ptr<texture>& target, texture_plane plane, VkOffset2D offset,
                        VkExtent2D extent, const void* data, uint32_t length);
    void retain_texture(const std::shared_ptr<texture>& resource);
    void resolve_texture(const std::shared_ptr<texture>& source, const std::shared_ptr<texture>& target);
    void generate_mipmaps(const std::shared_ptr<texture>& target);
    void copy_texture(const texture& source, texture_plane source_plane, const texture& target,
                      texture_plane target_plane, VkExtent2D extent);
    void recycle_uploads() noexcept;

    VkCommandBuffer commands{};
    std::unordered_set<std::shared_ptr<buffer>> buffers;

  private:
    uint32_t stage(std::span<const std::byte> data, uint32_t alignment);
    void copy_region(const std::shared_ptr<buffer>& source, const std::shared_ptr<buffer>& target,
                     const VkBufferCopy& range);
    void transfer_barrier();
    const framebuffer& require_framebuffer() const;
    void clear_active_attachment(const VkClearAttachment& clear, VkExtent2D extent);
    void begin_rendering();
    void prepare_rendering();
    void prepare_draw(const geometry_draw& draw, const khaoz_gpu_draw_indexed_desc* indexed = nullptr);
    void require_geometry(const geometry_draw& draw, const khaoz_gpu_draw_indexed_desc* indexed) const;
    void flush_geometry();
    void finish_rendering();

    device& owner_;
    image_layout_tracker layouts_;
    rendering_state rendering_;
    graphics_draw_state draw_;
    std::shared_ptr<const compute_pipeline> compute_pipeline_;
    std::array<graphics_set_binding, graphics_draw_state::set_slots> compute_sets_{};
    std::vector<uint32_t> compute_offsets_;
    shader_access_tracker shader_access_;
    geometry_bindings geometry_;
    std::vector<std::shared_ptr<buffer>> upload_chunks_;
    std::unordered_set<std::shared_ptr<const void>> retained_resources_;
    uint32_t upload_offset_{};
    VkCommandPool pool_{};
};

struct command_list {
    const std::shared_ptr<std::mutex> gate{std::make_shared<std::mutex>()};
    std::shared_ptr<recording> active;
    const std::shared_ptr<std::mutex> gate = std::make_shared<std::mutex>();
    bool sealed{};
};

struct fence {
    uint64_t completion{};
};

class device final : public gpu::backend_device {
  public:
    explicit device(uint32_t frames_in_flight = 3);
    ~device() override;
    gpu::backend_kind backend() const noexcept override { return gpu::backend_kind::vulkan; }
    void require_call(khaoz_gpu_handle owner) override;
    void frame_boundary(khaoz_gpu_handle owner) override;
    gpu::resolve_textures inspect_resolve(gpu::resolve_recording target,
                                          const khaoz_gpu_texture_resolve_desc& request) override;
    void resolve(gpu::resolve_recording target, const khaoz_gpu_texture_resolve_desc& request) override;
    void require_compute_recording(khaoz_gpu_handle owner, khaoz_gpu_handle commands) override;
    khaoz_gpu_handle create_shader_program(khaoz_gpu_handle owner, khaoz_gpu_kind kind,
                                           const gpu::shader_program_request& request) override;
    khaoz_gpu_handle create_compute_pipeline(khaoz_gpu_handle owner,
                                             const gpu::compute_pipeline_request& request) override;
    void set_compute_pipeline(khaoz_gpu_handle owner, khaoz_gpu_handle commands, khaoz_gpu_handle pipeline) override;
    void set_compute_resource_set(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                  const gpu::resource_set_binding& binding) override;
    gpu::dispatch_groups compute_dispatch_limits(khaoz_gpu_handle owner, khaoz_gpu_handle commands) override;
    void dispatch_compute(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                          const gpu::dispatch_groups& groups) override;
    device(const device&) = delete;
    device& operator=(const device&) = delete;

    void open(const khaoz_gpu_device_desc& desc);
    void bind_token(khaoz_gpu_handle token) noexcept { token_ = token; }
    khaoz_gpu_device_info describe() const;
    khaoz_gpu_device_info_v3 describe_capabilities(khaoz_gpu_handle owner) override;
    void require_resolve_recording(gpu::resolve_recording recording) override;
    void require_live() const;
    void require_open() const;
    bool is_closing() const { return closing_.load(); }
    uint64_t completed() const { return completed_.load(); }
    bool is_lost() const { return fault_.load() == VK_ERROR_DEVICE_LOST; }
    void queue_check(VkResult result, driver_call call);
    template <class F>
    uint64_t submit(std::unique_lock<std::mutex>& lock, const std::shared_ptr<recording>& work, F require_ready) {
        const auto serial = lock_texture_setup(lock, false);
        flush_texture_setup_locked(lock);
        require_ready();
        return submit_recording(work);
    }
    template <class F> void record_texture_setup(std::unique_lock<std::mutex>& lock, F record) {
        const auto serial = lock_texture_setup(lock, false);
        if (texture_setup_sealed_)
            flush_texture_setup_locked(lock);
        while_unlocked(lock, [&] {
            if (texture_setup_ == nullptr)
                texture_setup_ = std::make_shared<recording>(*this);
            record(*texture_setup_);
        });
        require_live();
    }
    void require_image_support(const VkImageCreateInfo& image) const;
    bool supports_color_blend(VkFormat format) const;
    bool supports_linear_blit(VkFormat format) const { return texture_support_.supports_linear_blit(format); }
    bool supports_texture_image(const VkImageCreateInfo& image) const { return texture_support_.admits(image); }
    bool supports_attachment_format(const khaoz_gpu_texture_desc& request) const noexcept;
    std::shared_ptr<buffer> acquire_upload(uint32_t length);
    void recycle_upload(std::shared_ptr<buffer>& chunk) noexcept;
    uint64_t poll();
    bool drain(std::unique_lock<std::mutex>& lock, uint64_t timeout_ns);
    struct staging_map_request {
        khaoz_gpu_handle id;
        khaoz_gpu_kind kind;
        uint32_t mode;
    };
    void* map_staging(std::unique_lock<std::mutex>& lock, std::shared_ptr<buffer> target, staging_map_request request);
    void close(std::unique_lock<std::mutex>& lock);
    void cancel_close() {
        validation_.cancel_teardown();
        closing_ = false;
    }
    void release() noexcept;
    void release_child(std::unique_lock<std::mutex>& lock, std::shared_ptr<const void> child);
    void release_completed(std::unique_lock<std::mutex>& lock, uint64_t cutoff,
                           std::optional<khaoz_gpu_handle> disposed = {});
    void deliver_validation(bool skip_if_busy = false) noexcept { validation_.deliver(token_, skip_if_busy); }
    std::unique_lock<std::mutex> lock_texture_map() { return texture_map_lock_.acquire(mutex); }

    template <class F> auto while_unlocked(std::unique_lock<std::mutex>& lock, F operation) {
        const unlocked_operation active{*this, lock};
        return operation();
    }

    std::mutex mutex;
    uniform_frames uniforms;
    VolkDeviceTable api{};
    VkDevice handle{};
    shader_module_cache shader_modules{api, handle};
    resource_layout_cache descriptor_layouts{api, handle};
    pipeline_layout_cache pipeline_layouts{api, handle};
    graphics_pipeline_compiler pipelines{api, handle};
    descriptor_pools descriptors;
    VmaAllocator allocator{};
    adapter physical{};
    bool sampler_anisotropy{};
    bool sampler_lod_bias{};
    VkPhysicalDeviceFeatures enabled_features{};

  private:
    friend class texture_map_test_access;
    texture_map_lock texture_map_lock_;

    class active_operation {
      public:
        explicit active_operation(device& owner);
        ~active_operation();
        active_operation(const active_operation&) = delete;
        active_operation& operator=(const active_operation&) = delete;

      private:
        device& owner_;
    };

    class unlocked_operation {
      public:
        unlocked_operation(device& owner, std::unique_lock<std::mutex>& lock);
        ~unlocked_operation();
        unlocked_operation(const unlocked_operation&) = delete;
        unlocked_operation& operator=(const unlocked_operation&) = delete;

      private:
        active_operation active_;
        std::unique_lock<std::mutex>& lock_;
    };

    void create_instance(uint32_t validation_mode);
    void select_adapter(const khaoz_gpu_device_desc& request);
    void create_device();
    void probe_attachment_formats();
    uint64_t submit_recording(const std::shared_ptr<recording>& work);
    std::unique_lock<std::mutex> lock_texture_setup(std::unique_lock<std::mutex>& lock, bool try_only);
    void flush_texture_setup_locked(std::unique_lock<std::mutex>& lock);
    struct timeline_wait {
        uint64_t cutoff;
        uint64_t timeout_ns;
    };

    bool wait_and_release(timeline_wait request);
    void query_completion(uint64_t cutoff);
    void observe_completion(uint64_t through) noexcept;
    void retire_recordings(uint64_t cutoff) noexcept;
    void publish_fault(VkResult result);
    void report_driver_failure(const char* operation, VkResult result) noexcept;

    loader module_;
    PFN_vkGetInstanceProcAddr get_instance_proc_{};
    VolkInstanceTable instance_api_{};
    VkInstance instance_{};
    validation validation_;
    VkQueue queue_{};
    VkSemaphore timeline_{};
    std::atomic_uint64_t submitted_{};
    std::atomic_uint64_t completed_{};
    std::mutex retirement_mutex_;
    uint64_t retired_{};
    texture_support texture_support_;
    std::array<khaoz_gpu_attachment_sample_counts, 32> attachment_samples_{};
    uint32_t sample_count_mask_{};
    uint32_t color_attachment_formats_{};
    uint32_t sampled_color_attachment_formats_{};
    uint32_t depth_attachment_formats_{};
    uint32_t sampled_depth_attachment_formats_{};
    uint32_t max_render_texture_dimension_{};
    std::list<std::shared_ptr<recording>> pending_;
    std::mutex texture_setup_mutex_;
    std::shared_ptr<recording> texture_setup_;
    bool texture_setup_sealed_{};
    std::array<std::shared_ptr<buffer>, 4> free_uploads_{};
    size_t free_upload_count_{};
    std::mutex activity_mutex_;
    std::condition_variable operations_drained_;
    size_t active_operations_{};
    std::atomic_bool closing_{};
    khaoz_gpu_handle token_{};
    std::atomic<VkResult> fault_{VK_SUCCESS};
};

} // namespace khaoz::vulkan
