#include "windowed_api.hpp"

#include "gpu/dispatch.hpp"
#include "platform_window_host.hpp"
#if defined(__APPLE__)
#include "gpu/metal/cocoa_frame_drawable.hpp"
#endif

#include <utility>

namespace khaoz::gpu {
namespace {

bool valid_window_kind(uint32_t kind) { return kind >= KHAOZ_GPU_WINDOW_WIN32 && kind <= KHAOZ_GPU_WINDOW_PLATFORM; }

bool valid_window_pair(const khaoz_gpu_borrowed_window_desc& window) {
    if (window.window == 0)
        return false;
    if (window.kind == KHAOZ_GPU_WINDOW_PLATFORM)
        return window.display_or_module == 0;
    if (!std::in_range<uintptr_t>(window.window) || !std::in_range<uintptr_t>(window.display_or_module))
        return false;
    if (window.kind == KHAOZ_GPU_WINDOW_XLIB && !std::in_range<uint32_t>(window.window))
        return false;
    return window.kind == KHAOZ_GPU_WINDOW_COCOA ? window.display_or_module == 0 : window.display_or_module != 0;
}

window_host requested_window_host(const khaoz_gpu_borrowed_window_desc& window, drawable_pixels pixels,
                                  uint32_t backend) {
    if (window.kind != KHAOZ_GPU_WINDOW_PLATFORM)
        return borrowed_window_host(window, pixels);
#if defined(KHAOZ_PLATFORM_WINDOW_LEASE)
    return platform_window_host(window, backend);
#else
    refuse_window(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_WINDOW_PLATFORM_LEASE_UNAVAILABLE,
                  "The platform window lease is unavailable", {.kind = window.kind, .backend = backend});
#endif
}

khaoz_gpu_handle open_windowed_device(const khaoz_gpu_device_windowed_desc& request, device_open_options options,
                                      std::unique_ptr<window_lease> lease) {
    const auto kind = lease->host().kind;
    const auto backend = request.startup.backend;
#if defined(__APPLE__)
    if (kind == KHAOZ_GPU_WINDOW_COCOA && backend == KHAOZ_GPU_BACKEND_METAL) {
        if (options.window_admission_only)
            return metal::admit_cocoa_window(options, std::move(lease));
        return metal::open_cocoa_frame_device(request.startup.legacy, options, std::move(lease));
    }
#endif
    if (kind == KHAOZ_GPU_WINDOW_COCOA)
        refuse_window(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_WINDOW_COCOA_UNAVAILABLE,
                      "The Cocoa presentation adapter is unavailable", {.kind = abi_u32(kind), .backend = backend});
    if (backend != KHAOZ_GPU_BACKEND_VULKAN || lease->host().vulkan.create == nullptr)
        refuse_window(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_WINDOW_KIND_UNSUPPORTED,
                      "The GPU backend does not support this window kind on this platform",
                      {.kind = abi_u32(kind), .backend = backend});
    return vulkan::open_windowed_gpu_device(request.startup.legacy, options, std::move(lease));
}

} // namespace

khaoz_status create_windowed_device(const khaoz_gpu_device_windowed_desc* input, khaoz_gpu_handle* id,
                                    khaoz_gpu_refusal* refusal, windowed_device_creator open) noexcept {
    return call(refusal, [&] {
        auto& token = output(id);
        token = 0;
        const auto& request = descriptor(input);
        const auto& window = descriptor(&request.window);
        const auto& startup = descriptor(&request.startup);
        static_cast<void>(descriptor(&startup.legacy));
        auto options = validated_device_options(startup);
        constexpr auto window_flags = abi_u32(KHAOZ_GPU_WINDOW_VSYNC) | abi_u32(KHAOZ_GPU_WINDOW_DRAWABLE_AVAILABLE) |
                                      abi_u32(KHAOZ_GPU_WINDOW_ADMISSION_ONLY);
        const bool drawable = (request.flags & abi_u32(KHAOZ_GPU_WINDOW_DRAWABLE_AVAILABLE)) != 0;
        const bool borrowed = window.kind != KHAOZ_GPU_WINDOW_PLATFORM;
        if ((request.flags & ~window_flags) != 0 || request.reserved != 0 || window.reserved != 0 ||
            (borrowed && drawable && (request.width == 0 || request.height == 0)))
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT, "Invalid windowed device flags");
        if (!valid_window_kind(window.kind))
            refuse_window(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_WINDOW_KIND, "Invalid window kind",
                          {.kind = window.kind, .backend = startup.backend});
        if (!valid_window_pair(window))
            refuse_window(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_WINDOW_HANDLES, "Invalid window handle pair",
                          {.kind = window.kind, .backend = startup.backend});
        options.window_vsync = (request.flags & abi_u32(KHAOZ_GPU_WINDOW_VSYNC)) != 0;
        options.window_admission_only = (request.flags & abi_u32(KHAOZ_GPU_WINDOW_ADMISSION_ONLY)) != 0;
        const auto host = requested_window_host(window, {request.width, request.height, drawable, 0}, startup.backend);
        token = open(request, options, std::make_unique<window_lease>(host, host.kind));
    });
}

} // namespace khaoz::gpu

khaoz_status KHAOZ_CALL khaoz_gpu_device_create_windowed(const khaoz_gpu_device_windowed_desc* input,
                                                         khaoz_gpu_handle* id, khaoz_gpu_refusal* refusal) {
    return khaoz::gpu::create_windowed_device(input, id, refusal, khaoz::gpu::open_windowed_device);
}
