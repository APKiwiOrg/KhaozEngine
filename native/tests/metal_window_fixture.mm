#include "metal_window_fixture.hpp"

#include "gpu/metal/cocoa_frame_drawable.hpp"
#include "gpu/presentation/windowed_api.hpp"

#include <bit>

namespace {

template <bool attached, bool split, bool framebuffer_only>
khaoz_gpu_handle create_window(const khaoz_gpu_device_windowed_desc& request, khaoz::gpu::device_open_options options,
                               std::unique_ptr<khaoz::gpu::window_lease> lease) {
    using namespace khaoz::gpu;
    using namespace khaoz::metal;
    if (options.window_admission_only)
        return admit_cocoa_window(options, std::move(lease));
    if constexpr (!attached) {
        auto host = lease->host();
        host.cocoa = [](const window_host& owner) {
            return cocoa_window_target{cocoa_target_kind::metal_layer,
                                       std::bit_cast<void*>(static_cast<uintptr_t>(owner.window))};
        };
        lease = std::make_unique<window_lease>(host, host.kind);
    }
    return open_cocoa_frame_device(request.startup.legacy, options, std::move(lease),
                                   {split, framebuffer_only, !attached});
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_test_open_metal_layer(const khaoz_gpu_device_windowed_desc* request,
                                                    khaoz_gpu_handle* owner, khaoz_gpu_refusal* refusal) {
    return khaoz::gpu::create_windowed_device(request, owner, refusal, create_window<false, true, true>);
}

khaoz_status KHAOZ_CALL khaoz_test_open_metal_readback_layer(const khaoz_gpu_device_windowed_desc* request,
                                                             khaoz_gpu_handle* owner, khaoz_gpu_refusal* refusal,
                                                             uint32_t split) {
    const auto open = split != 0 ? create_window<false, true, false> : create_window<false, false, false>;
    return khaoz::gpu::create_windowed_device(request, owner, refusal, open);
}

khaoz_status KHAOZ_CALL khaoz_test_open_metal_window(const khaoz_gpu_device_windowed_desc* request,
                                                     khaoz_gpu_handle* owner, khaoz_gpu_refusal* refusal) {
    return khaoz::gpu::create_windowed_device(request, owner, refusal, create_window<true, true, true>);
}
