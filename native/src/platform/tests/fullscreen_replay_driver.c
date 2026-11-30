#include "khaoz/khaoz_core.h"

#include <events/SDL_windowevents_c.h>
#include <video/SDL_sysvideo.h>

static void set_border(SDL_VideoDevice* device, SDL_Window* window, bool bordered) {
    (void)device;
    (void)window;
    (void)bordered;
}

static bool set_position(SDL_VideoDevice* device, SDL_Window* window) {
    (void)device;
    SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_MOVED, window->pending.x, window->pending.y);
    return true;
}

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_enable_fullscreen_controls(void) {
    const char* driver = SDL_GetCurrentVideoDriver();
    if (driver == NULL || SDL_strcmp(driver, "offscreen") != 0)
        return 0;

    SDL_VideoDevice* device = SDL_GetVideoDevice();
    SDL_VideoDisplay* display = SDL_GetVideoDisplay(SDL_GetPrimaryDisplay());
    if (display == NULL ||
        (display->num_fullscreen_modes == 0 && !SDL_AddFullscreenDisplayMode(display, &display->desktop_mode)))
        return 0;

    // Complete the offscreen driver so the replay still goes through SDL's regular window controls.
    device->SetWindowBordered = set_border;
    device->SetWindowPosition = set_position;
    return 1;
}

static SDL_Window* pending_entry;
static bool accepts_entry;

static SDL_FullscreenResult defer_entry(SDL_VideoDevice* device, SDL_Window* window, SDL_VideoDisplay* display,
                                        SDL_FullscreenOp operation) {
    (void)device;
    (void)display;
    if (operation == SDL_FULLSCREEN_OP_LEAVE) {
        pending_entry = NULL;
        return SDL_FULLSCREEN_SUCCEEDED;
    }

    pending_entry = window;
    return SDL_FULLSCREEN_PENDING;
}

static bool settle_entry(SDL_VideoDevice* device, SDL_Window* window) {
    (void)device;
    if (pending_entry == window) {
        pending_entry = NULL;
        if (accepts_entry)
            return SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_ENTER_FULLSCREEN, 0, 0);
    }
    return true;
}

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_defer_fullscreen_entry(int accept) {
    const char* driver = SDL_GetCurrentVideoDriver();
    if (driver == NULL || SDL_strcmp(driver, "offscreen") != 0)
        return 0;

    SDL_VideoDevice* device = SDL_GetVideoDevice();
    accepts_entry = accept != 0;
    pending_entry = NULL;
    device->SetWindowFullscreen = defer_entry;
    device->SyncWindow = settle_entry;
    return 1;
}
