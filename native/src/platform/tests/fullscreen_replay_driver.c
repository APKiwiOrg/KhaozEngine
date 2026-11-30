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

static const char pending_entry[] = "khaoz.fixture.pending_entry";
static const char enter_at_resize[] = "khaoz.fixture.enter_at_resize";
enum entry_outcome { decline, accept_entry, timeout, disconnect, enter_on_resize };
static enum entry_outcome entry_result;

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_bordered(SDL_WindowID id) {
    return (SDL_GetWindowFlags(SDL_GetWindowFromID(id)) & SDL_WINDOW_BORDERLESS) == 0;
}

static SDL_FullscreenResult defer_entry(SDL_VideoDevice* device, SDL_Window* window, SDL_VideoDisplay* display,
                                        SDL_FullscreenOp operation) {
    (void)device;
    (void)display;
    if (operation == SDL_FULLSCREEN_OP_LEAVE) {
        SDL_ClearProperty(SDL_GetWindowProperties(window), pending_entry);
        return SDL_FULLSCREEN_SUCCEEDED;
    }

    SDL_SetBooleanProperty(SDL_GetWindowProperties(window), pending_entry, true);
    return SDL_FULLSCREEN_PENDING;
}

typedef void(KHAOZ_CALL* control_callback)(void);
static control_callback during_sync;

KHAOZ_API void KHAOZ_CALL ke_platform_fixture_on_sync(control_callback callback) { during_sync = callback; }

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_has_display_mode(SDL_WindowID id) {
    return SDL_GetWindowFullscreenMode(SDL_GetWindowFromID(id)) != NULL;
}

static void (*original_resize)(SDL_VideoDevice*, SDL_Window*);

static void finish_entry_during_resize(SDL_VideoDevice* device, SDL_Window* window) {
    const SDL_PropertiesID properties = SDL_GetWindowProperties(window);
    if (!SDL_GetBooleanProperty(properties, enter_at_resize, false)) {
        original_resize(device, window);
        return;
    }
    SDL_ClearProperty(properties, enter_at_resize);
    SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_ENTER_FULLSCREEN, 0, 0);
}

static bool settle_entry(SDL_VideoDevice* device, SDL_Window* window) {
    const SDL_PropertiesID properties = SDL_GetWindowProperties(window);
    if (!SDL_GetBooleanProperty(properties, pending_entry, false))
        return true;
    SDL_ClearProperty(properties, pending_entry);
    if (during_sync != NULL) {
        const control_callback callback = during_sync;
        during_sync = NULL;
        callback();
    }
    if (entry_result == enter_on_resize) {
        SDL_SetBooleanProperty(properties, enter_at_resize, true);
        if (device->SetWindowSize != finish_entry_during_resize) {
            original_resize = device->SetWindowSize;
            device->SetWindowSize = finish_entry_during_resize;
        }
        return SDL_SetError("Unresolved fullscreen entry");
    }
    if (entry_result == timeout || entry_result == disconnect)
        return SDL_SetError("%s",
                            entry_result == timeout ? "Window synchronization timed out" : "Display disconnected");
    if (entry_result == accept_entry)
        return SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_ENTER_FULLSCREEN, 0, 0);
    return true;
}

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_defer_fullscreen_entry(int outcome) {
    const char* driver = SDL_GetCurrentVideoDriver();
    if (driver == NULL || SDL_strcmp(driver, "offscreen") != 0)
        return 0;

    SDL_VideoDevice* device = SDL_GetVideoDevice();
    entry_result = (enum entry_outcome)outcome;
    device->SetWindowFullscreen = defer_entry;
    device->SyncWindow = settle_entry;
    return 1;
}
