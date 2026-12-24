#include "device.hpp"
#include "gpu/device_open.hpp"
#include "gpu/validation_delivery.hpp"

#include <Foundation/Foundation.hpp>
#include <Metal/Metal.hpp>
#include <objc/runtime.h>

#include <algorithm>
#include <charconv>
#include <limits>
#include <string_view>
#include <utility>

namespace khaoz::metal {
void device::require_call(khaoz_gpu_handle owner) {
    gpu::validation_delivery::require_outside(owner);
    gpu::registry().inspect(0, owner, KHAOZ_GPU_KIND_DEVICE);
}

void device::read_native_memory(khaoz_gpu_handle owner, khaoz_gpu_device_memory& memory) {
    const device_activity::lease active(activity_);
    if (!active)
        gpu::refuse(KHAOZ_ERROR_STALE_HANDLE, KHAOZ_GPU_REASON_STALE, "The Metal device is closing", owner);
    const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
    memory.committed_bytes = device_->currentAllocatedSize();
    memory.architecture =
        gpu::abi_u32(device_->hasUnifiedMemory() ? KHAOZ_GPU_MEMORY_UNIFIED : KHAOZ_GPU_MEMORY_DISCRETE);
}

std::shared_ptr<texture> device::allocate_texture(const khaoz_gpu_texture_desc& request) {
    auto value = std::make_shared<texture>(adapter(), request);
    value->memory = {memory(),
                     {.textures = gpu::texel_payload(value->desc, value->slices(), value->staging_texel_bytes()),
                      .capacity = value->readback ? value->readback->storage->length() : 0}};
    return value;
}

khaoz_gpu_device_info_v3 device::describe_capabilities(khaoz_gpu_handle owner) {
    gpu::validation_delivery::require_outside(owner);
    gpu::registry().inspect(0, owner, KHAOZ_GPU_KIND_DEVICE);
    auto result = info_;
    result.legacy.device_lost = route().lost() ? 1u : 0u;
    return result;
}

void device::open(const khaoz_gpu_device_desc& request) {
    if (request.validation != gpu::abi_u32(KHAOZ_GPU_VALIDATION_OFF) &&
        request.validation != gpu::abi_u32(KHAOZ_GPU_VALIDATION_PROBE))
        gpu::refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_VALIDATION,
                    "Metal API validation is configured at process launch");

    device_ = NS::TransferPtr(MTL::CreateSystemDefaultDevice());
    if (!device_)
        gpu::refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_NO_DEVICES, "Metal found no default GPU");

    const auto* label = device_->name();
    const auto* utf8 = label != nullptr ? label->utf8String() : nullptr;
    const std::string_view name = utf8 != nullptr ? utf8 : "";
    if (request.select_adapter != nullptr ||
        (request.adapter_name != nullptr && name.find(request.adapter_name) == std::string_view::npos))
        gpu::refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_ADAPTER,
                    "The Metal backend opens the system default adapter");

    queue_ = NS::TransferPtr(device_->newCommandQueue(command_slots::limit));
    if (!queue_)
        gpu::refuse_driver(KHAOZ_ERROR_INTERNAL, KHAOZ_GPU_REASON_DRIVER, "Could not open the Metal command queue", 0,
                           "newCommandQueue");

    info_.features = gpu::abi_u32(KHAOZ_GPU_FEATURE_COMPLETION_FENCES) | gpu::abi_u32(KHAOZ_GPU_FEATURE_SHADOW_MAPS) |
                     gpu::abi_u32(KHAOZ_GPU_FEATURE_COMPUTE);
    timestamps_ = timestamp_support::probe(adapter());
    if (timestamps_.usable()) {
        info_.features |= gpu::abi_u32(KHAOZ_GPU_FEATURE_TIMESTAMPS);
        info_.timestamp_valid_bits = 64;
    }
    info_.legacy.sampler_anisotropy = 1;
    info_.legacy.max_color_attachments = color_attachment_limit;
    info_.legacy.max_render_texture_dimension = texture_extent_limit;
    info_.max_fragment_storage_buffers = buffer_argument_limit;
    info_.sample_count_mask = sample_count_mask(*device_.get());
    uniform_alignment_ =
        static_cast<uint32_t>(device_->minimumLinearTextureAlignmentForPixelFormat(MTL::PixelFormatBGRA8Unorm));
    if (uniform_alignment_ == 0)
        uniform_alignment_ = 16;
    info_.size = static_cast<uint32_t>(sizeof(info_));
    info_.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    std::ranges::copy(name.substr(0, sizeof(info_.legacy.adapter_name) - 1), info_.legacy.adapter_name);
}

void device::report_identity(khaoz_gpu_handle owner, const khaoz_gpu_device_desc& request) const {
    if (request.validation_sink == nullptr)
        return;

    const gpu::validation_delivery delivery{owner};
    const auto* name = object_getClassName(static_cast<id>(device_.get()));
    request.validation_sink(request.validation_context, 0, 0, "MetalDeviceClass", name);
    char registry_id[17]{};
    static_cast<void>(std::to_chars(registry_id, registry_id + 16, device_->registryID(), 16));
    request.validation_sink(request.validation_context, 0, 0, "MetalDeviceRegistryId", registry_id);
    constexpr auto first = static_cast<unsigned>(MTL::GPUFamilyApple1);
    constexpr auto last = static_cast<unsigned>(MTL::GPUFamilyApple11);
    unsigned family = 0;
    for (unsigned feature = last; feature >= first; --feature) {
        if (device_->supportsFamily(static_cast<MTL::GPUFamily>(feature))) {
            family = feature - first + 1;
            break;
        }
    }
    char text[std::numeric_limits<unsigned>::digits10 + 2]{};
    static_cast<void>(std::to_chars(text, text + sizeof(text) - 1, family));
    request.validation_sink(request.validation_context, 0, 0, "MetalDeviceAppleFamily", text);
}

khaoz_gpu_handle open_gpu_device(const khaoz_gpu_device_desc& request, gpu::device_open_options options) {
    const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
    auto candidate = std::make_shared<device>(options.frames_in_flight);
    candidate->freeze_pipeline_diagnostics(options.diagnostic_features);
    candidate->open(request);
    gpu::device_counter_values* counters{};
    const auto handle = gpu::registry().add_device(candidate, &counters);
    candidate->bind_counters(counters);
    candidate->route().bind(handle);
    try {
        candidate->report_identity(handle, request);
    } catch (...) {
        candidate->route().bind(0);
        gpu::registry().detach_device(handle);
        throw;
    }
    return handle;
}

std::optional<khaoz_gpu_refusal> destroy_gpu_device(khaoz_gpu_handle owner) {
    const auto target = device_for(owner);
    target->close(owner);
    return target->route().loss();
}

std::shared_ptr<device> device_for(khaoz_gpu_handle owner) {
    return std::static_pointer_cast<device>(gpu::registry().get<gpu::backend_device>(0, owner, KHAOZ_GPU_KIND_DEVICE));
}

std::shared_ptr<device> try_device_for(khaoz_gpu_handle owner, gpu::pin_wait wait) {
    return std::static_pointer_cast<device>(
        gpu::registry().try_get<gpu::backend_device>(0, owner, KHAOZ_GPU_KIND_DEVICE, wait));
}

std::unique_ptr<recording> device::open_recording(khaoz_gpu_handle list, bool retains_resources) {
    auto work = new_recording(list);
    allocate_recording(*work, retains_resources);
    return work;
}

std::unique_ptr<recording> device::new_recording(khaoz_gpu_handle list) {
    return std::make_unique<recording>(*this, slots_, list);
}

void device::begin(recording& work) {
    if (!cocoa_owner_)
        allocate_recording(work);
    work.segment = claim_segment(work);
}

void device::allocate_recording(recording& work, bool retains_resources) {
    route().require_live();
    auto ticket = cocoa_owner_ ? trace_.admit_buffer(owner_) : window_trace::buffer_ticket{};
    work.allocate(*queue_.get(), std::move(ticket), retains_resources);
}

void device::close(khaoz_gpu_handle owner) {
    if (cocoa_owner_) {
        close_cocoa(owner);
        return;
    }
    if (activity_.close() != device_activity::close_result::admitted)
        return;
    const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
    for (const auto& item : pending_) {
        if (!wait_budget(infinite_wait).wait(*item->completion, route()))
            break;
    }
    destroy_after_drain(owner);
}

void device::destroy_after_drain(khaoz_gpu_handle owner) {
    completion_->bind(0);
    auto children = [&] {
        try {
            return gpu::registry().detach_device(owner);
        } catch (...) {
            completion_->bind(owner);
            if (!cocoa_owner_)
                activity_.cancel_close();
            throw;
        }
    }();
    setup_.work.reset();
    setup_bytes_ = 0;
    completion_->stop();
    children.clear();
    patches_.clear();
    pending_.clear();
    uniform_upload_.reset();
    programs_.reset();
    timestamps_ = {};
    window_.reset();
    queue_.reset();
    device_.reset();
}

} // namespace khaoz::metal
