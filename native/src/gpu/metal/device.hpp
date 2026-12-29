#pragma once

#include "gpu/backend_device.hpp"
#include "gpu/device_loss.hpp"
#include "gpu/observed_mutex.hpp"
#include "recording.hpp"
#include "shader_program.hpp"
#include "test_checkpoint.hpp"
#include "timeline.hpp"
#include "uniform_upload.hpp"
#include "window_frames.hpp"
#include "window_trace.hpp"

#include <condition_variable>
#include <list>
#include <optional>
#include <span>

namespace khaoz::metal {

struct submission {
    explicit submission(uint64_t sequence) : value(sequence) {}
    uint64_t value;
    std::shared_ptr<completion_signal> completion = std::make_shared<completion_signal>();
    std::vector<buffer_use> uses;
    submissions prefixes;
    std::vector<texture_upload> uploads;
    upload_pool::recording buffer_uploads;
    std::shared_ptr<timestamp_recording> timestamp_keepalive;
    std::atomic_bool published{};
};

class device final : public gpu::backend_device, public std::enable_shared_from_this<device> {
  public:
    explicit device(uint32_t frames_in_flight) : frames_in_flight_(frames_in_flight) {}

    ~device() override { dispatch_release(submit_gate_); }

    gpu::backend_kind backend() const noexcept override { return gpu::backend_kind::metal; }
    gpu::legacy_backend legacy_route() const noexcept override { return gpu::legacy_backend::metal_native; }
    void require_call(khaoz_gpu_handle owner) override;
    void frame_boundary(khaoz_gpu_handle owner) override;
    void describe_loss(khaoz_gpu_device_loss& loss) const noexcept override { completion_->describe(loss); }
    void read_native_memory(khaoz_gpu_handle owner, khaoz_gpu_device_memory& memory) override;
    void frame_boundary_trace(khaoz_gpu_handle owner, const khaoz_gpu_trace_arm_desc* arm);
    khaoz_gpu_presentation_snapshot read_presentation(khaoz_gpu_handle owner) override;
    void configure_presentation(khaoz_gpu_handle owner, const khaoz_gpu_presentation_config&) override;
    void prepare_window(std::unique_ptr<gpu::window_lease> lease, gpu::device_open_options, cocoa_frame_policy);
    khaoz_gpu_handle publish_window(const khaoz_gpu_device_desc& request);
    void bind_framebuffer(recording&, khaoz_gpu_handle, std::shared_ptr<const framebuffer>,
                          const khaoz_gpu_attachment_store_desc&);
    captured_frame copyable_frame(khaoz_gpu_handle owner);
    void prepare_drawable_write(recording&);
    std::shared_ptr<const present_receipt> latest_present();
    gpu::resolve_textures inspect_resolve(gpu::resolve_recording recording,
                                          const khaoz_gpu_texture_resolve_desc& request) override;
    void resolve(gpu::resolve_recording recording, const khaoz_gpu_texture_resolve_desc& request) override;
    khaoz_gpu_attachment_clear_state read_attachment_clear_state(gpu::attachment_clear_target target) override;
    khaoz_gpu_device_info_v3 describe_capabilities(khaoz_gpu_handle owner) override;
    khaoz_gpu_framebuffer_info describe_framebuffer(gpu::framebuffer_query query) override;
    khaoz_gpu_handle create_timestamp_pool(gpu::timestamp_pool_request request) override;
    gpu::timestamp_recording_info inspect_timestamp_recording(gpu::timestamp_recording_target target) override;
    void record_timestamps(const gpu::timestamp_record_request& request) override;
    gpu::timestamp_read try_resolve_timestamps(const gpu::timestamp_poll_request& request) override;
    bool acquire_timestamp_call() noexcept override { return activity_.enter(); }
    void release_timestamp_call() noexcept override { activity_.leave(); }
    void finish_timestamp_tail(recording& work);
    void freeze_pipeline_diagnostics(uint32_t flags) override;
    gpu::diagnostic_read read_pipeline_diagnostics(const gpu::diagnostic_request& request) override;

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

    void open(const khaoz_gpu_device_desc& request);
    void report_identity(khaoz_gpu_handle owner, const khaoz_gpu_device_desc& request) const;
    void close(khaoz_gpu_handle owner);

    std::shared_ptr<texture> allocate_texture(const khaoz_gpu_texture_desc& request);
    void bind_counters(gpu::device_counter_values* counters) noexcept { counters_ = counters; }
    gpu::device_counter_values* counters() const noexcept { return counters_; }
    MTL::Device& adapter() const noexcept { return *device_.get(); }
    std::unique_ptr<recording> new_recording(khaoz_gpu_handle list);
    void begin(recording& work);
    uint32_t frame_count() const noexcept { return frames_in_flight_; }
    uint32_t uniform_alignment() const noexcept { return uniform_alignment_; }
    device_activity& activity() noexcept { return activity_; }
    completion_route& route() const noexcept { return *completion_; }
    std::mutex& state() noexcept { return state_; }
    gpu::observed_mutex& readback_gate() noexcept { return readback_gate_; }
    uniform_upload& partial_uniform_upload() noexcept { return uniform_upload_; }
    // Rises when a map or a readback opens, so a recorder repeats its CPU access checks only then.
    uint64_t cpu_accesses() const noexcept { return cpu_accesses_.load(); }
    void note_cpu_access() noexcept { ++cpu_accesses_; }
    completion_test_checkpoints& test_checkpoints() noexcept { return test_checkpoints_; }
    timestamp_test_checkpoints& timestamp_checkpoints() noexcept { return timestamp_checkpoints_; }

    uint32_t claim_segment(recording&);
    uint32_t current_segment() const noexcept { return current_segment_; }
    uint64_t completed_value() noexcept;
    bool fence_ready(const fence& completion);
    bool copy_completed_buffer(const buffer_use& use, const fence& completion, void* data);
    std::shared_ptr<submission> conflicting_work(const buffer_use& use) const noexcept;
    std::shared_ptr<submission> conflicting_write(const buffer_use& use) const noexcept;
    std::shared_ptr<submission> protected_prefix(const buffer_use& use) const noexcept;
    void wait_for(const std::shared_ptr<submission>& item) const;
    void await_completion(std::unique_lock<std::mutex>& state, uint64_t value);
    bool drain(const wait_budget& budget);
    bool drain(const wait_budget& budget, std::optional<gpu::measured_wait>& waiting);
    struct close_drain_request {
        khaoz_gpu_handle owner;
        uint64_t timeout_ns;
    };
    void drain_for_close(close_drain_request request);
    void submit(command_list& list, khaoz_gpu_handle owner, std::span<const khaoz_gpu_handle> fence_ids);
    void queue_texture_upload(khaoz_gpu_handle id, std::shared_ptr<texture> target,
                              const khaoz_gpu_texture_region& region, MTL::Buffer& upload, uint64_t pitch);
    void flush_texture_setup();
    void write(const buffer_use& use, const void* data);
    void write_all(khaoz_gpu_handle owner, const buffer_use& use, const void* data);
    void settle_current_segment(const buffer& target, std::optional<gpu::measured_wait>* waiting);
    void unmap_buffer(khaoz_gpu_handle owner, khaoz_gpu_handle id);
    void release_child(khaoz_gpu_handle owner, khaoz_gpu_handle id);

  private:
    friend class texture_setup_test_access;
    friend struct recording;

    class submission_turn {
      public:
        explicit submission_turn(device& owner, bool bounded = false);
        explicit operator bool() const noexcept { return entered_; }
        ~submission_turn();
        submission_turn(const submission_turn&) = delete;
        submission_turn& operator=(const submission_turn&) = delete;

      private:
        device& owner_;
        bool entered_{};
    };

    struct uniform_patch {
        buffer_use use;
        std::vector<std::byte> bytes;
    };

    struct setup_commit {
        std::shared_ptr<submission> item;
        std::unique_ptr<recording> work;
    };

    std::unique_ptr<recording> open_recording(khaoz_gpu_handle list, bool retains_resources = true);
    void allocate_recording(recording&, bool retains_resources = true);
    void flush_setup_under_turn();
    std::optional<setup_commit> reserve_setup(submissions& retired, bool bounded);
    void commit_setup(setup_commit setup);
    std::shared_ptr<submission> next_submission() const;
    bool schedule(recording& work, const std::shared_ptr<submission>& item);
    void commit(command_list& list, std::span<const khaoz_gpu_handle> fence_ids,
                std::span<const std::shared_ptr<fence>> fences);
    void submit_prefix(recording&);
    void schedule_window_present(khaoz_gpu_handle owner);
    void service_frame_trace(const khaoz_gpu_trace_arm_desc* arm);
    void close_cocoa(khaoz_gpu_handle owner);
    void destroy_after_drain(khaoz_gpu_handle owner);
    uint64_t ready_value() const noexcept;
    std::shared_ptr<submission> conflicting_work_after(const buffer_use& use, uint64_t through) const noexcept;
    std::unique_lock<gpu::observed_mutex> readback_admission(bool bounded);
    void retire_completed(submissions& retired) noexcept;
    void apply_patches(uint32_t segment, std::list<uniform_patch>& applied);
    void await_uniform_segment(const recording& work, std::unique_lock<std::mutex>& state);

    const uint32_t frames_in_flight_;
    device_activity activity_;
    std::unique_ptr<window_frames> window_;
    bool cocoa_owner_{};
    bool cocoa_closing_{};
    khaoz_gpu_handle owner_{};
    uint32_t uniform_alignment_{16};
    NS::SharedPtr<MTL::Device> device_;
    NS::SharedPtr<MTL::CommandQueue> queue_;
    window_trace trace_;
    uniform_upload uniform_upload_;
    std::shared_ptr<upload_pool> upload_pool_ = std::make_shared<upload_pool>();
    shader_cache programs_;
    std::shared_ptr<command_slots> slots_ = std::make_shared<command_slots>();
    khaoz_gpu_device_info_v3 info_{};
    timestamp_support timestamps_;
    bool compiler_metadata_{true};

    std::shared_ptr<completion_route> completion_ = std::make_shared<completion_route>();
    completion_test_checkpoints test_checkpoints_;
    timestamp_test_checkpoints timestamp_checkpoints_;
    std::mutex state_;
    // Probe admission shares queue and buffer metadata with state mutations, outside driver and host calls.
    gpu::observed_mutex readback_gate_;
    dispatch_semaphore_t submit_gate_{dispatch_semaphore_create(1)};
    std::condition_variable publication_changed_;
    submissions pending_;
    command_list setup_;
    uint64_t setup_bytes_{};
    std::atomic_uint64_t submitted_{};
    std::atomic_uint64_t completed_{};
    uint32_t next_segment_{1 % frames_in_flight_};
    uint32_t current_segment_{};
    std::array<uint64_t, max_segments> segment_owner_{};
    std::array<std::weak_ptr<segment_reservation>, max_segments> segment_reservations_;
    std::shared_ptr<segment_counts> unsubmitted_ = std::make_shared<segment_counts>();
    std::list<uniform_patch> patches_;
    gpu::device_counter_values* counters_{};
    std::atomic_uint64_t cpu_accesses_{};
};

std::shared_ptr<device> device_for(khaoz_gpu_handle owner);
std::shared_ptr<device> try_device_for(khaoz_gpu_handle owner, gpu::pin_wait wait = gpu::pin_wait::immediate);

} // namespace khaoz::metal
