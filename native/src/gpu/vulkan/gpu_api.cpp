#include "dispatch.hpp"
#include "gpu/legacy_vulkan.hpp"
#include "gpu/presentation/windowed_api.hpp"

#include <array>
#include <limits>
#include <new>

using namespace khaoz::gpu;
using khaoz::vulkan::deliver_validation_on_exit;
using khaoz::vulkan::device_for;
using khaoz::vulkan::with_owner;

void khaoz::vulkan::device::read_native_memory(khaoz_gpu_handle, khaoz_gpu_device_memory& memory) {
    const std::lock_guard lock(mutex);
    // A faulted device and one whose close gave up still own their memory.
    require_open();
    std::array<VmaBudget, VK_MAX_MEMORY_HEAPS> heaps{};
    vmaGetHeapBudgets(allocator, heaps.data());
    memory.live_allocation_count = 0;
    for (const auto& heap : heaps) {
        memory.committed_bytes += heap.statistics.blockBytes;
        memory.live_allocation_count += heap.statistics.blockCount;
    }
}

void khaoz::vulkan::device::require_call(khaoz_gpu_handle owner) {
    gpu::validation_delivery::require_outside(owner);
    std::lock_guard lock(mutex);
    require_operational();
}

namespace {

khaoz_gpu_handle open_vulkan_device(const khaoz_gpu_device_desc& request, device_open_options options,
                                    std::unique_ptr<window_lease> lease, PFN_vkGetInstanceProcAddr injected_loader) {
    if (request.validation > abi_u32(KHAOZ_GPU_VALIDATION_PROBE)) {
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT, "Unknown GPU validation mode");
    }
    const bool windowed = lease != nullptr;
    auto device = std::make_shared<khaoz::vulkan::device>(options.frames_in_flight);
    device->freeze_pipeline_diagnostics(options.diagnostic_features);
    device->open(request, std::move(lease), injected_loader, windowed && !options.window_admission_only);
    device->deliver_validation();
    if (options.window_admission_only)
        return 0;
    device->configure_window_frames(options.window_vsync);
    const auto token = [&] {
        std::lock_guard lock(device->mutex);
        device_counter_values* counters{};
        const auto registered = registry().add_device(device, &counters);
        device->bind_token(registered, counters);
        return registered;
    }();
    if (!windowed)
        return token;
    device->start_window_frames();
    device->deliver_validation();
    return token;
}

} // namespace

khaoz_gpu_handle khaoz::vulkan::open_gpu_device(const khaoz_gpu_device_desc& request, device_open_options options) {
    return open_vulkan_device(request, options, {}, nullptr);
}

khaoz_gpu_handle khaoz::vulkan::open_windowed_gpu_device(const khaoz_gpu_device_desc& request,
                                                         device_open_options options,
                                                         std::unique_ptr<window_lease> lease,
                                                         PFN_vkGetInstanceProcAddr injected_loader) {
    return open_vulkan_device(request, options, std::move(lease), injected_loader);
}

khaoz_status khaoz::vulkan::legacy::device_describe(khaoz_gpu_handle id, khaoz_gpu_device_info* info,
                                                    khaoz_gpu_refusal* refusal) {
    return with_owner(id, refusal, [&] {
        const auto device = device_for(id);
        std::lock_guard lock(device->mutex);
        output(info) = device->describe();
    });
}

khaoz_status khaoz::vulkan::legacy::device_describe_v2(khaoz_gpu_handle id, khaoz_gpu_device_info_v2* info,
                                                       khaoz_gpu_refusal* refusal) {
    return with_owner(id, refusal, [&] {
        static_cast<void>(descriptor(info));
        const auto device = device_for(id);
        std::lock_guard lock(device->mutex);
        *info = {sizeof(*info), KHAOZ_GPU_DESCRIPTOR_VERSION, device->describe(),
                 device->physical.properties.limits.maxPerStageDescriptorStorageBuffers};
    });
}

// The C ABI fixes the widths of the handle and timeout, which carry distinct units.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status khaoz::vulkan::legacy::device_wait(khaoz_gpu_handle id, uint64_t timeout_ns, uint32_t* completed,
                                                khaoz_gpu_refusal* refusal) {
    return with_owner(id, refusal, [&] {
        output(completed) = 0;
        const bool lost = end_on_loss(id, refusal, [&] {
            require_not_lost(id);
            if (timeout_ns != std::numeric_limits<uint64_t>::max()) {
                registry().inspect(0, id, KHAOZ_GPU_KIND_DEVICE);
                const auto device = khaoz::vulkan::try_device_for(id);
                if (device == nullptr)
                    return;
                std::unique_lock queue(device->submission_gate, std::try_to_lock);
                if (!queue || !device->queue_available())
                    return;
                std::unique_lock lock(device->mutex, std::try_to_lock);
                if (lock)
                    *completed = device->drain({queue, lock}, timeout_ns);
                return;
            }
            const auto device = device_for(id);
            const deliver_validation_on_exit delivery{*device, true};
            std::unique_lock queue(device->submission_gate);
            device->require_queue_available();
            std::unique_lock lock(device->mutex);
            *completed = device->drain({queue, lock}, timeout_ns);
        });
        // Nothing on a lost device is still running.
        if (lost)
            *completed = 1;
    });
}

khaoz_status khaoz::vulkan::legacy::device_drain_for_close(khaoz_gpu_handle id, uint64_t timeout_ns,
                                                           khaoz_gpu_refusal* refusal) {
    return with_owner(id, refusal,
                      [&] { end_on_loss(id, refusal, [&] { device_for(id)->drain_for_close(timeout_ns); }); });
}

khaoz_status khaoz::vulkan::legacy::device_destroy(khaoz_gpu_handle id, khaoz_gpu_refusal* refusal) {
    return with_owner(id, refusal, [&] {
        const auto device = device_for(id);
        device->require_window_call_idle();
        const deliver_validation_on_exit delivery{*device};
        std::unique_lock lock(device->mutex);
        device->close(lock);
        const auto loss = loss_record(id);
        auto children = [&] {
            try {
                return registry().detach_device(id);
            } catch (const std::bad_alloc&) {
                device->cancel_close();
                device->refuse_window_close_allocation_failure();
                throw;
            } catch (...) {
                device->cancel_close();
                throw;
            }
        }();
        lock.unlock();
        children.clear();
        device->release();
        if (loss && refusal != nullptr)
            *refusal = *loss;
    });
}

// The C ABI fixes the handle types and checks the resource against its owner.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status khaoz::vulkan::legacy::resource_destroy(khaoz_gpu_handle owner, khaoz_gpu_handle id,
                                                     khaoz_gpu_refusal* refusal) {
    return with_owner(owner, refusal, [&] {
        const auto device = device_for(owner);
        std::unique_lock lock(device->mutex);
        device->require_open();
        if (device->owns_presentation_framebuffer(id))
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_WINDOW_FRAMEBUFFER_OWNED,
                   "The framebuffer belongs to the window presentation", id);
        device->release_completed(lock, device->completed(), id);
    });
}
