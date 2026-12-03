#include "gpu/backend_device.hpp"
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
namespace {

class device final : public gpu::backend_device {
  public:
    explicit device(uint32_t frames_in_flight) : frames_in_flight_(frames_in_flight) {}

    ~device() override {
        const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
        queue_.reset();
        device_.reset();
    }

    gpu::backend_kind backend() const noexcept override { return gpu::backend_kind::metal; }

    void require_call(khaoz_gpu_handle owner) override {
        gpu::validation_delivery::require_outside(owner);
        gpu::registry().inspect(0, owner, KHAOZ_GPU_KIND_DEVICE);
    }

    khaoz_gpu_device_info_v3 describe_capabilities(khaoz_gpu_handle owner) override {
        require_call(owner);
        return info_;
    }

    void open(const khaoz_gpu_device_desc& request) {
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

        queue_ = NS::TransferPtr(device_->newCommandQueue());
        if (!queue_)
            gpu::refuse_driver(KHAOZ_ERROR_INTERNAL, KHAOZ_GPU_REASON_DRIVER, "Could not open the Metal command queue",
                               0, "newCommandQueue");

        info_.size = static_cast<uint32_t>(sizeof(info_));
        info_.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        std::ranges::copy(name.substr(0, sizeof(info_.legacy.adapter_name) - 1), info_.legacy.adapter_name);
    }

    void report_identity(khaoz_gpu_handle owner, const khaoz_gpu_device_desc& request) const {
        if (request.validation_sink == nullptr)
            return;

        const gpu::validation_delivery delivery{owner};
        const auto* name = object_getClassName(reinterpret_cast<id>(device_.get()));
        request.validation_sink(request.validation_context, 0, 0, "MetalDeviceClass", name);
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

  private:
    [[maybe_unused]] const uint32_t frames_in_flight_;
    NS::SharedPtr<MTL::Device> device_;
    NS::SharedPtr<MTL::CommandQueue> queue_;
    khaoz_gpu_device_info_v3 info_{};
};

} // namespace

khaoz_gpu_handle open_gpu_device(const khaoz_gpu_device_desc& request, gpu::device_open_options options) {
    const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
    auto candidate = std::make_shared<device>(options.frames_in_flight);
    candidate->freeze_pipeline_diagnostics(options.diagnostic_features);
    candidate->open(request);
    const auto handle = gpu::registry().add_device(candidate);
    try {
        candidate->report_identity(handle, request);
    } catch (...) {
        gpu::registry().detach_device(handle);
        throw;
    }
    return handle;
}

void destroy_gpu_device(khaoz_gpu_handle owner) {
    const auto retained = gpu::registry().get<gpu::backend_device>(0, owner, KHAOZ_GPU_KIND_DEVICE);
    gpu::registry().detach_device(owner);
}

} // namespace khaoz::metal
