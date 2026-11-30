#include "khaoz/khaoz_core.h"
#include "platform/fullscreen_wait.h"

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
enum entry_outcome { decline, accept_entry, timeout, disconnect };
static enum entry_outcome entry_result;

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_bordered(SDL_WindowID id) {
    return (SDL_GetWindowFlags(SDL_GetWindowFromID(id)) & SDL_WINDOW_BORDERLESS) == 0;
}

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

static Uint64 fixture_ticks;

static Uint64 read_fixture_ticks(void) { return fixture_ticks; }

static int dispatch_fault(void* context, Sint64 remaining) {
    (void)context;
    if (entry_result == disconnect)
        return -1;
    fixture_ticks += (Uint64)remaining;
    return 1;
}

static bool settle_entry(SDL_VideoDevice* device, SDL_Window* window) {
    (void)device;
    if (pending_entry == window) {
        pending_entry = NULL;
        if (entry_result == timeout || entry_result == disconnect) {
            const bool configured = false;
            fixture_ticks = 0;
            return khaoz_wait_for_configure(NULL, dispatch_fault, read_fixture_ticks, 1, &configured);
        }
        if (entry_result == accept_entry)
            return SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_ENTER_FULLSCREEN, 0, 0);
    }
    return true;
}

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_defer_fullscreen_entry(int outcome) {
    const char* driver = SDL_GetCurrentVideoDriver();
    if (driver == NULL || SDL_strcmp(driver, "offscreen") != 0)
        return 0;

    SDL_VideoDevice* device = SDL_GetVideoDevice();
    entry_result = (enum entry_outcome)outcome;
    pending_entry = NULL;
    device->SetWindowFullscreen = defer_entry;
    device->SyncWindow = settle_entry;
    return 1;
}
