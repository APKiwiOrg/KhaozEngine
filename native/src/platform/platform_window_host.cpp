#include "gpu/presentation/platform_window_host.hpp"

#include "platform_state.hpp"

#include <bit>
#include <mutex>

namespace khaoz::platform {
namespace {

[[noreturn]] void refuse_lease(const char* message, uint32_t backend = 0) {
    gpu::refuse_window(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_WINDOW_PLATFORM_LEASE_UNAVAILABLE, message,
                       {.kind = KHAOZ_GPU_WINDOW_PLATFORM, .backend = backend});
}

Window& window_of(const gpu::window_host& host) { return *static_cast<Window*>(host.context); }

Window& find_window(const khaoz_gpu_borrowed_window_desc& request, uint32_t backend) {
    // The outer call can hold the runtime mutex, so this check comes first.
    if (OwnerCall::active())
        refuse_lease("A platform operation is already active on this thread", backend);
    auto& platform = runtime();
    const std::lock_guard lock(platform.mutex);
    if (!platform.on_owner())
        gpu::refuse_window(KHAOZ_ERROR_WRONG_OWNER, KHAOZ_GPU_REASON_WINDOW_THREAD,
                           "The platform window lease requires the UI owner thread",
                           {.kind = KHAOZ_GPU_WINDOW_PLATFORM, .backend = backend});
    auto* window = platform.find(std::bit_cast<khaoz_platform_window*>(static_cast<uintptr_t>(request.window)));
    if (window == nullptr)
        gpu::refuse_window(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_WINDOW_HANDLES,
                           "The platform window token is unknown or destroyed",
                           {.kind = KHAOZ_GPU_WINDOW_PLATFORM, .backend = backend});
    return *window;
}

khaoz_gpu_borrowed_window_desc native_window(SDL_Window* window, uint32_t backend) {
    khaoz_platform_native_handles handles{};
    if (native_handles(window, handles) != KHAOZ_OK)
        refuse_lease("The platform window has no presentation handles", backend);
    khaoz_gpu_borrowed_window_desc native{};
    native.window = std::bit_cast<uintptr_t>(handles.window);
    native.display_or_module = std::bit_cast<uintptr_t>(handles.display);
    switch (handles.kind) {
    case KHAOZ_PLATFORM_WINDOW_KIND_COCOA:
        native.kind = KHAOZ_GPU_WINDOW_COCOA;
        break;
    case KHAOZ_PLATFORM_WINDOW_KIND_WIN32:
        native.kind = KHAOZ_GPU_WINDOW_WIN32;
        native.display_or_module = std::bit_cast<uintptr_t>(
            SDL_GetPointerProperty(SDL_GetWindowProperties(window), SDL_PROP_WINDOW_WIN32_INSTANCE_POINTER, nullptr));
        break;
    case KHAOZ_PLATFORM_WINDOW_KIND_X11:
        native.kind = KHAOZ_GPU_WINDOW_XLIB;
        break;
    case KHAOZ_PLATFORM_WINDOW_KIND_WAYLAND:
        native.kind = KHAOZ_GPU_WINDOW_WAYLAND;
        break;
    default:
        refuse_lease("The platform window system has no GPU equivalent", backend);
    }
    return native;
}

void retain(const gpu::window_host& host, gpu::window_acquisition& acquisition) {
    if (!window_of(host).lease.acquire())
        refuse_lease("The platform window is already leased");
    acquisition.acquired();
}

void release(const gpu::window_host& host) noexcept { window_of(host).lease.release(); }

gpu::drawable_pixels drawable(const gpu::window_host& host) {
    auto& window = window_of(host);
    const auto [pixels, sequence] = window.lease.snapshot(window.native);
    return {pixels.width, pixels.height, pixels.available, sequence, pixels.backing_scale};
}

#if defined(__APPLE__)
gpu::cocoa_window_target content_view(const gpu::window_host& host) {
    return {gpu::cocoa_target_kind::content_view,
            cocoa_content_view(std::bit_cast<void*>(static_cast<uintptr_t>(host.window)))};
}
#endif

} // namespace
} // namespace khaoz::platform

khaoz::gpu::window_host khaoz::gpu::platform_window_host(const khaoz_gpu_borrowed_window_desc& request,
                                                         uint32_t backend) {
    auto& window = platform::find_window(request, backend);
    if (window.lease.held())
        platform::refuse_lease("The platform window is already leased", backend);
    auto host = borrowed_window_host(platform::native_window(window.native, backend), {});
    host.context = &window;
    host.retain = platform::retain;
    host.release = platform::release;
    host.drawable = platform::drawable;
    host.pixels = platform::drawable(host);
#if defined(__APPLE__)
    if (host.kind == KHAOZ_GPU_WINDOW_COCOA)
        host.cocoa = platform::content_view;
#endif
    return host;
}
