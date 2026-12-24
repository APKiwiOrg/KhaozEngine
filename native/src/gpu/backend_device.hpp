#pragma once

#include "handles.hpp"
#include "memory_ledger.hpp"
#include "query_contract.hpp"

#include <array>
#include <memory>
#include <optional>
#include <span>

namespace khaoz::gpu {

enum class backend_kind : uint8_t { vulkan, metal };

struct shader_program_request {
    std::span<const khaoz_gpu_shader_payload> stages;
    std::span<const khaoz_gpu_shader_binding_v2> bindings;
    std::array<uint32_t, 3> workgroup;
};

struct compute_pipeline_request {
    khaoz_gpu_handle program;
    std::span<const khaoz_gpu_handle> layouts;
};

struct resource_set_binding {
    khaoz_gpu_handle set;
    uint32_t slot;
    uint32_t dynamic_offset;
};

struct resolve_recording {
    khaoz_gpu_handle owner;
    khaoz_gpu_handle commands;
};

struct resolve_texture {
    uint32_t width;
    uint32_t height;
    uint32_t format;
    uint32_t usage;
    uint32_t samples;
};

struct resolve_textures {
    resolve_texture source;
    resolve_texture destination;
    bool recording;
};

struct attachment_clear_target {
    khaoz_gpu_handle owner;
    khaoz_gpu_handle commands;
};

struct framebuffer_query {
    khaoz_gpu_handle owner;
    khaoz_gpu_handle framebuffer;
};

using dispatch_groups = std::array<uint32_t, 3>;

class backend_device {
  public:
    virtual ~backend_device() = default;
    virtual backend_kind backend() const noexcept = 0;
    virtual legacy_backend legacy_route() const noexcept {
        return backend() == backend_kind::metal ? legacy_backend::metal_unsupported : legacy_backend::vulkan;
    }
    virtual void require_call(khaoz_gpu_handle owner) = 0;
    virtual void frame_boundary(khaoz_gpu_handle owner);
    // Only the boundary's thread calls this, once per boundary. Each loss is given once.
    virtual std::optional<khaoz_gpu_refusal> take_surface_loss() noexcept { return std::nullopt; }
    // The registry already holds the first call and its result. A backend adds the driver's own sentence.
    virtual void describe_loss(khaoz_gpu_device_loss&) const noexcept {}
    const std::shared_ptr<memory_ledger>& memory() const noexcept { return memory_; }
    // Adds what only the driver or its allocator knows to the ledger's totals.
    virtual void read_native_memory(khaoz_gpu_handle owner, khaoz_gpu_device_memory&) {
        refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED, "Device memory totals are unavailable", owner);
    }
    virtual khaoz_gpu_presentation_snapshot read_presentation(khaoz_gpu_handle owner);
    virtual void configure_presentation(khaoz_gpu_handle owner, const khaoz_gpu_presentation_config&) {
        require_call(owner);
    }
    virtual khaoz_gpu_device_info_v3 describe_capabilities(khaoz_gpu_handle owner);
    virtual khaoz_gpu_framebuffer_info describe_framebuffer(framebuffer_query query);
    virtual khaoz_gpu_handle create_timestamp_pool(timestamp_pool_request request);
    virtual timestamp_recording_info inspect_timestamp_recording(timestamp_recording_target target);
    // Revalidate the recording under the backend gate and retain the pool through submission.
    virtual void record_timestamps(const timestamp_record_request& request);
    // Recheck loss after polling completion and before reading ticks from retained pool storage.
    virtual timestamp_read try_resolve_timestamps(const timestamp_poll_request& request);
    virtual void freeze_pipeline_diagnostics(uint32_t flags);
    // Enforce the admitted counts before allocating or enumerating. A zero-byte probe materializes no evidence.
    virtual diagnostic_read read_pipeline_diagnostics(const diagnostic_request& request);
    virtual resolve_textures inspect_resolve(resolve_recording recording,
                                             const khaoz_gpu_texture_resolve_desc& request);
    // The backend rechecks the live recording and handles before emitting work.
    virtual void resolve(resolve_recording recording, const khaoz_gpu_texture_resolve_desc& request);
    virtual khaoz_gpu_attachment_clear_state read_attachment_clear_state(attachment_clear_target target);

    // Publish the token under the backend lifetime gate and consume borrowed spans before returning.
    virtual khaoz_gpu_handle create_shader_program(khaoz_gpu_handle owner, khaoz_gpu_kind,
                                                   const shader_program_request&) {
        require_call(owner);
        refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED, "Typed shader creation is unavailable", owner);
    }

    // Compute hooks recheck child tokens under the backend lifetime gate before recording or publishing.
    virtual khaoz_gpu_handle create_compute_pipeline(khaoz_gpu_handle owner, const compute_pipeline_request& request);
    virtual void set_compute_pipeline(khaoz_gpu_handle owner, khaoz_gpu_handle commands, khaoz_gpu_handle pipeline);
    virtual void set_compute_resource_set(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                          const resource_set_binding& binding);
    virtual dispatch_groups compute_dispatch_limits(khaoz_gpu_handle owner, khaoz_gpu_handle commands);
    virtual void dispatch_compute(khaoz_gpu_handle owner, khaoz_gpu_handle commands, const dispatch_groups& groups);

  protected:
    virtual void require_resolve_recording(resolve_recording recording);
    virtual void require_compute_recording(khaoz_gpu_handle owner, khaoz_gpu_handle commands);

  public:
    virtual bool acquire_timestamp_call() noexcept { return true; }
    virtual void release_timestamp_call() noexcept {}

  protected:
    backend_device() = default;
    backend_device(const backend_device&) = delete;
    backend_device& operator=(const backend_device&) = delete;

  private:
    std::shared_ptr<memory_ledger> memory_{std::make_shared<memory_ledger>()};
};

inline khaoz_gpu_handle handles::add_device(const std::shared_ptr<backend_device>& device,
                                            device_counter_values** counters) {
    uint32_t backend_flag{};
    switch (device->legacy_route()) {
    case legacy_backend::vulkan:
        break;
    case legacy_backend::metal_unsupported:
        backend_flag = static_cast<uint32_t>(handle_flag::metal_device);
        break;
    case legacy_backend::metal_native:
        backend_flag = static_cast<uint32_t>(handle_flag::native_metal_device);
        break;
    }
    std::lock_guard lock(mutex_);
    return slots_.add({0, abi_u32(KHAOZ_GPU_KIND_DEVICE) | backend_flag}, device, counters);
}

inline auto backend_for(khaoz_gpu_handle owner) {
    auto backend = registry().get<backend_device>(0, owner, KHAOZ_GPU_KIND_DEVICE);
    backend->require_call(owner);
    return backend;
}

} // namespace khaoz::gpu
