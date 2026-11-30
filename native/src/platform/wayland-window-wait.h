#include "fullscreen_wait.h"

static void khaoz_configured(void* data, struct wl_callback* callback, uint32_t serial) {
    (void)callback;
    (void)serial;
    *(bool*)data = true;
}

static int khaoz_dispatch_configure(void* context, Sint64 remaining) {
    SDL_VideoDevice* device = (SDL_VideoDevice*)context;
    struct wl_display* display = device->internal->display;
    if (WAYLAND_wl_display_get_error(display) || Wayland_WaitEventTimeout(device, remaining) <= 0)
        return -1;
    return WAYLAND_wl_display_dispatch_pending(display) < 0 ? -1 : 1;
}

static bool khaoz_configure_failure(SDL_VideoDevice* device) {
    if (WAYLAND_wl_display_get_error(device->internal->display))
        return SDL_SetError("Wayland display disconnected");
    return SDL_SetError("Wayland window configure timed out");
}

static bool khaoz_wait_for_window_event(SDL_VideoDevice* device, Uint64 deadline) {
    const Uint64 now = SDL_GetTicksNS();
    return (now < deadline && khaoz_dispatch_configure(device, (Sint64)(deadline - now)) > 0) ||
           khaoz_configure_failure(device);
}

static bool khaoz_wayland_roundtrip(SDL_VideoDevice* device, Uint64 deadline) {
    static const struct wl_callback_listener listener = {khaoz_configured};
    bool configured = false;
    struct wl_callback* callback = wl_display_sync(device->internal->display);
    if (!callback)
        return SDL_SetError("Wayland could not queue a window configure barrier");
    const bool settled =
        wl_callback_add_listener(callback, &listener, &configured) == 0 &&
        khaoz_wait_for_configure(device, khaoz_dispatch_configure, SDL_GetTicksNS, deadline, &configured);
    wl_callback_destroy(callback);
    return settled || khaoz_configure_failure(device);
}
