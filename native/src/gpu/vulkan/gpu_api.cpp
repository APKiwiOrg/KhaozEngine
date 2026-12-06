#include "dispatch.hpp"
#include "gpu/legacy_vulkan.hpp"
#include "gpu/presentation/windowed_api.hpp"

#include <limits>

using namespace khaoz::gpu;
using khaoz::vulkan::deliver_validation_on_exit;
using khaoz::vulkan::device_for;
using khaoz::vulkan::with_owner;

void khaoz::vulkan::device::require_call(khaoz_gpu_handle owner) {
    gpu::validation_delivery::require_outside(owner);
    std::lock_guard lock(mutex);
    require_live();
}

namespace {

khaoz_gpu_handle open_vulkan_device(const khaoz_gpu_device_desc& request, device_open_options options,
                                    std::unique_ptr<window_lease> lease, PFN_vkGetInstanceProcAddr injected_loader) {
    if (request.validation > abi_u32(KHAOZ_GPU_VALIDATION_PROBE)) {
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT, "Unknown GPU validation mode");
    }
    auto device = std::make_shared<khaoz::vulkan::device>(options.frames_in_flight);
    device->freeze_pipeline_diagnostics(options.diagnostic_features);
    device->open(request, std::move(lease), injected_loader);
    device->deliver_validation();
    if (options.window_admission_only)
        return 0;
    std::lock_guard lock(device->mutex);
    device_counter_values* counters{};
    const auto token = registry().add_device(device, &counters);
    device->bind_token(token, counters);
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

khaoz_status khaoz::vulkan::legacy::device_read_counters(khaoz_gpu_handle id, khaoz_gpu_device_counters* counters,
                                                         khaoz_gpu_refusal* refusal) {
    return with_owner(id, refusal, [&] {
        static_cast<void>(descriptor(counters));
        *counters = registry().read_counters(id);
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
        if (timeout_ns != std::numeric_limits<uint64_t>::max()) {
            registry().inspect(0, id, KHAOZ_GPU_KIND_DEVICE);
            const auto device = khaoz::vulkan::try_device_for(id);
            if (device == nullptr)
                return;
            std::unique_lock queue(device->submission_gate, std::try_to_lock);
            if (!queue)
                return;
            std::unique_lock lock(device->mutex, std::try_to_lock);
            if (lock)
                *completed = device->drain({queue, lock}, timeout_ns);
            return;
        }
        const auto device = device_for(id);
        const deliver_validation_on_exit delivery{*device, true};
        std::unique_lock queue(device->submission_gate);
        std::unique_lock lock(device->mutex);
        *completed = device->drain({queue, lock}, timeout_ns);
    });
}

khaoz_status khaoz::vulkan::legacy::device_destroy(khaoz_gpu_handle id, khaoz_gpu_refusal* refusal) {
    return with_owner(id, refusal, [&] {
        const auto device = device_for(id);
        device->require_window_owner();
        const deliver_validation_on_exit delivery{*device};
        std::unique_lock lock(device->mutex);
        device->close(lock);
        auto children = [&] {
            try {
                return registry().detach_device(id);
            } catch (...) {
                device->cancel_close();
                throw;
            }
        }();
        lock.unlock();
        children.clear();
        device->release();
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
        device->release_completed(lock, device->completed(), id);
    });
}
