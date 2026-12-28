#pragma once

#include "descriptor_pools.hpp"
#include "device_activity.hpp"
#include "framebuffer.hpp"
#include "geometry_bindings.hpp"
#include "gpu/backend_device.hpp"
#include "gpu/device_loss.hpp"
#include "graphics_draw_state.hpp"
#include "graphics_pipeline.hpp"
#include "image_layout_tracker.hpp"
#include "loader.hpp"
#include "memory.hpp"
#include "shader_access_tracker.hpp"
#include "shader_module_cache.hpp"
#include "surface_admission.hpp"
#include "texture_map_lock.hpp"
#include "texture_support.hpp"
#include "uniform_frames.hpp"
#include "uniform_front.hpp"
#include "validation.hpp"
#include "window_frames.hpp"

#include <array>
#include <atomic>
#include <cstddef>
#include <list>
#include <memory>
#include <mutex>
#include <optional>
#include <span>
#include <unordered_set>

namespace khaoz::vulkan {

using device_state_lock = std::unique_lock<gpu::observed_mutex>;

struct adapter {
    VkPhysicalDevice handle{};
    VkPhysicalDeviceProperties properties{};
    VkDriverId driver_id{VK_DRIVER_ID_MAX_ENUM};
    uint32_t queue_family{};
    uint32_t timestamp_valid_bits{};
    bool llvmpipe{};
    bool moltenvk{};
    bool portability_subset{};
    bool portability_sampler_lod_bias{};
    uint32_t vertex_stride_alignment{1};
    bool shader_float_controls{};
    bool pipeline_statistics{};
    std::array<uint8_t, 16> persistent_id{};
    std::array<uint8_t, 16> driver_uuid{};
    const char* rejection{};
    std::optional<surface_admission> presentation;
};

VkResult enumerate_adapters(const VolkInstanceTable&, VkInstance, uint32_t* count, VkPhysicalDevice* devices);
[[noreturn]] void refuse_no_devices();

class device;
class texture;
class compute_pipeline;
class vulkan_timestamp_pool;
struct texture_plane;
struct timestamp_submission;

class recording {
  public:
    explicit recording(device& owner);
    // A list begun on a lost device has no command buffer, because no command reaches it.
    struct dropped {};
    recording(device& owner, dropped);
    ~recording();
    recording(const recording&) = delete;
    recording& operator=(const recording&) = delete;

    void end();
    void end(device_state_lock& lock);
    void begin_timestamps(const std::shared_ptr<vulkan_timestamp_pool>& pool,
                          const gpu::timestamp_record_request& marker);
    void arm_timestamp_tail(const std::shared_ptr<vulkan_timestamp_pool>& pool, khaoz_gpu_handle token);
    void prepare_timestamp_write() { finish_rendering(); }
    bool timestamp_tail_armed() const noexcept { return timestamp_tail_ != nullptr; }
    bool has_timestamps() const noexcept { return timestamp_submission_ != nullptr; }
    VkFence prepare_host_completion();
    bool has_host_completion() const noexcept { return host_completion_ != VK_NULL_HANDLE; }
    VkResult wait_host_completion(uint64_t timeout_ns) const;
    void submit_timestamps(uint64_t completion) noexcept;
    void initialize_presentation_image(VkImage image);
    const auto& bound_frame() const noexcept { return bound_frame_; }
    bool writes_presentation() const noexcept { return writes_presentation_; }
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
    void retain_set(const std::shared_ptr<const resource_set>& set);
    void list_buffer(const std::shared_ptr<buffer>& resource);
    void transition_texture(const texture& target, VkImageSubresourceRange range, image_use use);
    void upload_texture(const std::shared_ptr<texture>& target, texture_plane plane, VkOffset2D offset,
                        VkExtent2D extent, const void* data, uint32_t length);
    void retain_texture(const std::shared_ptr<texture>& resource);
    void resolve_texture(const std::shared_ptr<texture>& source, const std::shared_ptr<texture>& target);
    void generate_mipmaps(const std::shared_ptr<texture>& target);
    void copy_texture(const texture& source, texture_plane source_plane, const texture& target,
                      texture_plane target_plane, VkExtent2D extent);
    void copy_swapchain_color(const std::shared_ptr<texture>& target);
    void recycle_uploads() noexcept;
    uint32_t uniform_segments() const noexcept { return uniform_segments_; }
    VkCommandBuffer front_commands() const noexcept { return front_.commands(); }
    bool updates_all_uniform_frames() const noexcept { return updates_all_uniform_frames_; }

    VkCommandBuffer commands{};
    // May name a buffer twice, when another recording listed it in between.
    std::vector<std::shared_ptr<buffer>> buffers;

  private:
    void note_uniform_segment(uint32_t frame) noexcept { uniform_segments_ |= uint32_t{1} << frame; }
    uint32_t stage(std::span<const std::byte> data, uint32_t alignment);
    void copy_region(const std::shared_ptr<buffer>& source, const std::shared_ptr<buffer>& target,
                     const VkBufferCopy& range);
    void transfer_barrier();
    void copy_image_to_texture(VkImage source, VkImageSubresourceLayers source_plane, const texture& target,
                               texture_plane target_plane, VkExtent2D extent);
    const framebuffer& require_framebuffer() const;
    void clear_active_attachment(const VkClearAttachment& clear, VkExtent2D extent);
    void begin_rendering();
    void prepare_rendering();
    // Returns the slots whose shader accesses the draw adds, for note_draw.
    uint32_t prepare_draw(const geometry_draw& draw, const khaoz_gpu_draw_indexed_desc* indexed = nullptr);
    void note_draw(uint32_t slots);
    void require_geometry(const geometry_draw& draw, const khaoz_gpu_draw_indexed_desc* indexed) const;
    void flush_geometry();
    void finish_rendering();
    void prepare_end();
    void seal();

    device& owner_;
    VkFence host_completion_{};
    image_layout_tracker layouts_;
    rendering_state rendering_;
    std::shared_ptr<const presentation_frame> bound_frame_;
    bool writes_presentation_{};
    graphics_draw_state draw_;
    std::shared_ptr<const compute_pipeline> compute_pipeline_;
    std::array<graphics_set_binding, graphics_draw_state::set_slots> compute_sets_{};
    std::vector<uint32_t> compute_offsets_;
    shader_access_tracker shader_access_;
    geometry_bindings geometry_;
    std::vector<std::shared_ptr<buffer>> upload_chunks_;
    uniform_front front_;
    std::unordered_set<std::shared_ptr<const void>> retained_resources_;
    inline static std::atomic_uint64_t last_id_{};
    const uint64_t id_{++last_id_};
    std::shared_ptr<timestamp_submission> timestamp_submission_;
    std::shared_ptr<vulkan_timestamp_pool> timestamp_tail_;
    khaoz_gpu_handle timestamp_tail_token_{};
    uint32_t upload_offset_{};
    uint32_t uniform_segments_{};
    bool updates_all_uniform_frames_{};
    VkCommandPool pool_{};
};

struct command_list {
    std::shared_ptr<recording> active;
    const std::shared_ptr<std::mutex> gate = std::make_shared<std::mutex>();
    uint64_t recording_id{};
    bool sealed{};
    bool encoding_timestamps{};
    bool submitting{};
};

struct fence {
    uint64_t completion{};
    bool submitting{};
};

struct submission_admission {
    std::unique_lock<gpu::observed_mutex>& queue;
    device_state_lock& state;
};

class device final : public gpu::backend_device {
  public:
    explicit device(uint32_t frames_in_flight = 3);
    ~device() override;
    gpu::backend_kind backend() const noexcept override { return gpu::backend_kind::vulkan; }
    void require_call(khaoz_gpu_handle owner) override;
    khaoz_gpu_framebuffer_info describe_framebuffer(gpu::framebuffer_query query) override;
    void frame_boundary(khaoz_gpu_handle owner) override;
    std::optional<khaoz_gpu_refusal> take_surface_loss() noexcept override;
    void read_native_memory(khaoz_gpu_handle owner, khaoz_gpu_device_memory& memory) override;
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

    void open(const khaoz_gpu_device_desc& desc, std::unique_ptr<gpu::window_lease> lease = {},
              PFN_vkGetInstanceProcAddr injected_loader = nullptr, bool enable_frames = false);
    void require_window_owner() const;
    void require_window_call_idle() const;
    void require_queue_available() const;
    bool queue_available() const noexcept;
    void configure_window_frames(bool vsync);
    void start_window_frames();
    khaoz_gpu_presentation_snapshot presentation_snapshot() const;
    khaoz_gpu_presentation_snapshot_v2 presentation_observation() const;
    const framebuffer& require_copyable_frame() const;
    void update_window_config(const khaoz_gpu_presentation_config& config);
    bool owns_presentation_framebuffer(khaoz_gpu_handle id) const noexcept;
    uint32_t require_window_format() const;
    std::shared_ptr<const framebuffer> resolve_framebuffer(khaoz_gpu_handle id) const;
    void require_current_frame(const recording& work, khaoz_gpu_handle commands) const;
    VkQueue present_queue() const noexcept { return present_queue_; }
    bool has_present_fences() const noexcept {
        return physical.presentation && physical.presentation->fence_extension != nullptr;
    }
    VkResult wait_for_present_queue();
    void bind_token(khaoz_gpu_handle token, gpu::device_counter_values* counters = nullptr) noexcept {
        token_ = token;
        counters_ = counters;
    }
    khaoz_gpu_device_info describe() const;
    khaoz_gpu_device_info_v3 describe_capabilities(khaoz_gpu_handle owner) override;
    bool timestamps_supported() const noexcept;
    void freeze_pipeline_diagnostics(uint32_t flags) override;
    gpu::diagnostic_read read_pipeline_diagnostics(const gpu::diagnostic_request& request) override;
    bool pipeline_statistics_requested() const noexcept { return compiler_metadata_; }
    VkPipelineCreateFlags pipeline_capture_flags() const noexcept;
    khaoz_gpu_handle create_timestamp_pool(gpu::timestamp_pool_request request) override;
    gpu::timestamp_recording_info inspect_timestamp_recording(gpu::timestamp_recording_target target) override;
    void record_timestamps(const gpu::timestamp_record_request& request) override;
    gpu::timestamp_read try_resolve_timestamps(const gpu::timestamp_poll_request& request) override;
    bool acquire_timestamp_call() noexcept override;
    void release_timestamp_call() noexcept override;
    void require_resolve_recording(gpu::resolve_recording recording) override;
    void require_open() const;
    // Admits a lost device, whose objects stay valid for every call that submits nothing.
    void require_operational() const;
    void require_live() const;
    bool is_closing() const { return activity_.closing(); }
    uint64_t completed() const { return completed_.load(); }
    bool is_lost() const { return fault() == VK_ERROR_DEVICE_LOST; }
    void queue_check(VkResult result, driver_call call);
    uint64_t submit(submission_admission admission, const std::shared_ptr<recording>& work);
    void flush_texture_setup(device_state_lock& lock);
    template <class F> void record_texture_setup(device_state_lock& lock, F record) {
        std::unique_lock queue(submission_gate, std::try_to_lock);
        if (!queue) {
            while_unlocked(lock, [&] { queue.lock(); });
            require_operational();
        }
        require_queue_available();
        // Nothing submits this work again, so keeping it would only hold its uploads.
        if (is_lost())
            return;
        while_unlocked(lock, [&] {
            if (texture_setup_ == nullptr)
                texture_setup_ = std::make_shared<recording>(*this);
            record(*texture_setup_);
        });
        require_operational();
    }
    void require_image_support(const VkImageCreateInfo& image) const;
    bool supports_color_blend(VkFormat format) const;
    bool supports_linear_blit(VkFormat format) const { return texture_support_.supports_linear_blit(format); }
    bool supports_texture_image(const VkImageCreateInfo& image) const { return texture_support_.admits(image); }
    bool supports_attachment_format(const khaoz_gpu_texture_desc& request) const noexcept;
    std::shared_ptr<buffer> acquire_upload(uint32_t length);
    void recycle_upload(std::shared_ptr<buffer>& chunk) noexcept;
    uint64_t poll();
    bool drain(submission_admission admission, uint64_t timeout_ns);
    void drain_for_close(uint64_t timeout_ns);
    struct staging_map_request {
        khaoz_gpu_handle id;
        khaoz_gpu_kind kind;
        uint32_t mode;
    };
    void* map_staging(submission_admission admission, std::shared_ptr<buffer> target, staging_map_request request);
    void close(device_state_lock& lock);
    void refuse_window_close_allocation_failure() const;
    void cancel_close() {
        validation_.cancel_teardown();
        activity_.reopen();
    }
    void release() noexcept;
    void release_child(device_state_lock& lock, std::shared_ptr<const void> child);
    void release_completed(device_state_lock& lock, uint64_t cutoff, std::optional<khaoz_gpu_handle> disposed = {},
                           std::shared_ptr<const void> accepted = {});
    void deliver_validation(bool skip_if_busy = false) noexcept { validation_.deliver(token_, skip_if_busy); }
    device_state_lock lock_texture_map() { return texture_map_lock_.acquire(mutex); }

    template <class F> auto while_unlocked(device_state_lock& lock, F operation) {
        const unlocked_operation active{*this, lock};
        return operation();
    }

    gpu::observed_mutex mutex;
    gpu::observed_mutex submission_gate;
    uniform_frames uniforms;
    VolkDeviceTable api{};
    VkDevice handle{};
    shader_module_cache shader_modules{api, handle};
    resource_layout_cache descriptor_layouts{api, handle};
    pipeline_layout_cache pipeline_layouts{api, handle};
    pipeline_cache cached_pipelines{api, handle};
    graphics_pipeline_compiler pipelines{api, handle, cached_pipelines};
    descriptor_pools descriptors;
    VmaAllocator allocator{};
    adapter physical{};
    bool sampler_anisotropy{};
    bool sampler_lod_bias{};
    VkPhysicalDeviceFeatures enabled_features{};

  private:
    friend class texture_map_test_access;
    friend class device_activity_test_access;
    texture_map_lock texture_map_lock_;

    class active_operation {
      public:
        explicit active_operation(device& owner);
        active_operation(device& owner, const device_state_lock&);
        ~active_operation();
        active_operation(const active_operation&) = delete;
        active_operation& operator=(const active_operation&) = delete;

      private:
        device& owner_;
    };

    class unlocked_operation {
      public:
        unlocked_operation(device& owner, device_state_lock& lock);
        ~unlocked_operation();
        unlocked_operation(const unlocked_operation&) = delete;
        unlocked_operation& operator=(const unlocked_operation&) = delete;

      private:
        active_operation active_;
        device_state_lock& lock_;
    };

    void create_instance(uint32_t validation_mode, window_extension_request extensions);
    void select_adapter(const khaoz_gpu_device_desc& request);
    void create_device();
    void probe_attachment_formats();
    uint64_t submit_recording(device_state_lock& lock, const std::shared_ptr<recording>& work);
    enum class gate_access : uint8_t { blocking, bounded };
    void detach_texture_setup();
    bool flush_detached_texture_setup(gate_access access);
    uint64_t submit_to_queue(const std::shared_ptr<recording>& work, gate_access access, frame_submit_sync sync = {});
    frame_submit_sync window_submit_sync(const recording& work) const noexcept;
    void publish_image_writer(const recording& work, uint64_t sequence) noexcept;
    VkResult acquire_window_frame();
    void apply_window_result(VkResult result, driver_call call);
    void present_window_frame();
    VkResult present_acquired_frame();
    VkResult submit_window_sync(VkSemaphore wait, uint64_t value, VkSemaphore signal = VK_NULL_HANDLE);
    void recreate_window_generation(const window_options& options, bool initial = false);
    VkResult discard_window_frame();
    void withdraw_window_generation();
    void collect_window_generations();
    void ensure_window_orphan();
    const char* present_completion_call() const noexcept {
        return has_present_fences() ? "vkWaitForFences" : "vkQueueWaitIdle";
    }
    void close_window_frames();
    [[noreturn]] void refuse_window_close_retry(VkResult result, const char* call) const;
    struct timeline_wait {
        uint64_t cutoff;
        uint64_t timeout_ns;
    };
    struct host_completion_budget {
        uint64_t timeout_ns{};
        gpu::wait_counter::clock::time_point start{};
        uint64_t remaining() const noexcept;
    };

    bool wait_for_timeline(timeline_wait request, gpu::wait_counter* counter = nullptr);
    const char* wait_for_submitted(timeline_wait request, gpu::wait_counter* counter = nullptr);
    const char* wait_for_closing_submissions(timeline_wait request);
    bool wait_and_release(timeline_wait request, gpu::wait_counter* counter = nullptr);
    void advance_uniform_frame();
    void query_completion(uint64_t cutoff);
    void observe_completion(uint64_t through) noexcept;
    bool retire_recordings(uint64_t cutoff, gate_access access = gate_access::blocking) noexcept;
    std::optional<VkResult> retire_recordings(uint64_t cutoff, gate_access access,
                                              host_completion_budget budget) noexcept;
    void publish_fault(VkResult result, const char* call);
    VkResult fault() const;
    void report_driver_failure(const char* operation, VkResult result) noexcept;

    std::unique_ptr<gpu::window_lease> window_lease_;
    std::thread::id window_owner_;
    uint32_t window_kind_{};
    uint32_t instance_api_version_{};
    uint32_t instance_features_{};
    uint32_t device_features_{};
    present_fence_support present_fences_{};
    loader module_;
    PFN_vkGetInstanceProcAddr get_instance_proc_{};
    VolkInstanceTable instance_api_{};
    VkInstance instance_{};
    std::optional<gpu::vulkan_surface> surface_;
    validation validation_;
    VkQueue queue_{};
    VkQueue present_queue_{};
    window_frames window_frames_;
    VkSemaphore timeline_{};
    std::atomic_uint64_t submitted_{};
    std::atomic_uint64_t completed_{};
    std::mutex retirement_mutex_;
    texture_support texture_support_;
    std::array<khaoz_gpu_attachment_sample_counts, 32> attachment_samples_{};
    uint32_t sample_count_mask_{};
    uint32_t color_attachment_formats_{};
    uint32_t sampled_color_attachment_formats_{};
    uint32_t depth_attachment_formats_{};
    uint32_t sampled_depth_attachment_formats_{};
    uint32_t max_render_texture_dimension_{};
    struct retirement_slot {
        explicit retirement_slot(uint64_t value) : sequence(value) {}
        const uint64_t sequence;
        std::shared_ptr<recording> work;
        uint32_t deferred_patches{};
    };
    retirement_slot* reserve_retirement(uint64_t sequence, gate_access access);
    struct detached_setup {
        std::shared_ptr<recording> work;
        bool sealed{};
    };
    std::list<retirement_slot> pending_;
    std::shared_ptr<recording> texture_setup_;
    std::list<detached_setup> detached_texture_setup_;
    bool timestamp_host_work_{};
    std::array<std::shared_ptr<buffer>, 4> free_uploads_{};
    size_t free_upload_count_{};
    device_activity activity_;
    khaoz_gpu_handle token_{};
    gpu::device_counter_values* counters_{};
    bool compiler_metadata_{};
};

} // namespace khaoz::vulkan
