#pragma once

#include "gpu/presentation/windowed_api.hpp"
#include "platform_replay.hpp"

#include <bit>
#include <memory>
#include <utility>

namespace khaoz::platform::test {

constexpr uint64_t published_window = 0x51;
constexpr uint64_t published_display = 0x52;

// An offscreen window carrying the handles a desktop driver would publish.
struct PresentableWindow : Window {
    SDL_Window* native{};

    void create(const char* title, khaoz_gpu_window_kind kind = KHAOZ_GPU_WINDOW_XLIB) {
        Window::create(title);
        native = SDL_GetWindowFromID(route(title));
        const auto properties = SDL_GetWindowProperties(native);
        REQUIRE(properties != 0);
        auto* window = std::bit_cast<void*>(static_cast<uintptr_t>(published_window));
        auto* display = std::bit_cast<void*>(static_cast<uintptr_t>(published_display));
        switch (kind) {
        case KHAOZ_GPU_WINDOW_WIN32:
            REQUIRE(SDL_SetPointerProperty(properties, SDL_PROP_WINDOW_WIN32_HWND_POINTER, window));
            REQUIRE(SDL_SetPointerProperty(properties, SDL_PROP_WINDOW_WIN32_INSTANCE_POINTER, display));
            return;
        case KHAOZ_GPU_WINDOW_XLIB:
            REQUIRE(SDL_SetNumberProperty(properties, SDL_PROP_WINDOW_X11_WINDOW_NUMBER, Sint64{published_window}));
            REQUIRE(SDL_SetPointerProperty(properties, SDL_PROP_WINDOW_X11_DISPLAY_POINTER, display));
            return;
        case KHAOZ_GPU_WINDOW_WAYLAND:
            REQUIRE(SDL_SetPointerProperty(properties, SDL_PROP_WINDOW_WAYLAND_SURFACE_POINTER, window));
            REQUIRE(SDL_SetPointerProperty(properties, SDL_PROP_WINDOW_WAYLAND_DISPLAY_POINTER, display));
            return;
        case KHAOZ_GPU_WINDOW_COCOA:
            REQUIRE(SDL_SetPointerProperty(properties, SDL_PROP_WINDOW_COCOA_WINDOW_POINTER, window));
            return;
        case KHAOZ_GPU_WINDOW_PLATFORM:
            FAIL("A platform token is not a native system");
        }
    }
};

inline khaoz_gpu_device_windowed_desc lease_request(khaoz_platform_window* token,
                                                    khaoz_gpu_backend backend = KHAOZ_GPU_BACKEND_METAL) {
    khaoz_gpu_device_windowed_desc request{};
    request.size = sizeof(request);
    request.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    request.width = 640;
    request.height = 480;
    request.flags = KHAOZ_GPU_WINDOW_DRAWABLE_AVAILABLE;
    request.window.size = sizeof(request.window);
    request.window.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    request.window.kind = KHAOZ_GPU_WINDOW_PLATFORM;
    request.window.window = std::bit_cast<uintptr_t>(token);
    request.startup.size = sizeof(request.startup);
    request.startup.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    request.startup.legacy.size = sizeof(request.startup.legacy);
    request.startup.legacy.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    request.startup.backend = backend;
    return request;
}

struct LeaseAttempt {
    khaoz_status status{};
    khaoz_gpu_refusal refusal{};
    std::unique_ptr<gpu::window_lease> lease;
};

// Takes the exported request path up to the backend and hands the lease to the test.
inline LeaseAttempt request_lease(const khaoz_gpu_device_windowed_desc& request) {
    static thread_local std::unique_ptr<gpu::window_lease> opened;
    LeaseAttempt attempt;
    khaoz_gpu_handle device{};
    attempt.status = gpu::create_windowed_device(&request, &device, &attempt.refusal,
                                                 [](const khaoz_gpu_device_windowed_desc&, gpu::device_open_options,
                                                    std::unique_ptr<gpu::window_lease> lease) -> khaoz_gpu_handle {
                                                     opened = std::move(lease);
                                                     return 1;
                                                 });
    attempt.lease = std::move(opened);
    return attempt;
}

inline LeaseAttempt request_lease(khaoz_platform_window* token) { return request_lease(lease_request(token)); }

inline void require_destroy_refused(khaoz_platform_window* token) {
    khaoz_platform_result result{};
    CHECK(khaoz_platform_window_destroy(token, &result) == KHAOZ_ERROR_FAULTED);
    CHECK(result.reason == KHAOZ_PLATFORM_REASON_WINDOW_LEASED);
}

} // namespace khaoz::platform::test
