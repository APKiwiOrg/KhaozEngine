#include "khaoz/khaoz_core.h"

#include <events/SDL_windowevents_c.h>
#include <video/SDL_sysvideo.h>

static void set_border(SDL_VideoDevice* device, SDL_Window* window, bool bordered) {
    (void)device;
    (void)window;
    (void)bordered;
}

static bool moves_refused;

static bool set_position(SDL_VideoDevice* device, SDL_Window* window) {
    (void)device;
    if (moves_refused)
        return SDL_SetError("Window move refused");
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

static const char scaled_display[] = "khaoz.fixture.scaled_display";

static SDL_DisplayID covering_display(SDL_Window* window) {
    const SDL_Rect bounds = {window->x, window->y, window->w, window->h};
    return SDL_GetDisplayForRect(&bounds);
}

// SDL's Win32 driver keeps the size it asks for, and takes the size Windows suggests when a move reaches another scale.
// It drops both requests while the window is maximized. For a minimized one it drops the move and ignores the size
// Windows then reports.
static bool unplaced(const SDL_Window* window) {
    return (window->flags & (SDL_WINDOW_MAXIMIZED | SDL_WINDOW_MINIMIZED)) != 0;
}

static void resize_across_scales(SDL_VideoDevice* device, SDL_Window* window) {
    (void)device;
    if (unplaced(window)) {
        window->last_size_pending = false;
        return;
    }
    SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_RESIZED, window->pending.w, window->pending.h);
    SDL_SetNumberProperty(SDL_GetWindowProperties(window), scaled_display, covering_display(window));
}

static bool move_across_scales(SDL_VideoDevice* device, SDL_Window* window) {
    if (unplaced(window))
        return true;
    const SDL_PropertiesID properties = SDL_GetWindowProperties(window);
    const SDL_DisplayID before =
        (SDL_DisplayID)SDL_GetNumberProperty(properties, scaled_display, covering_display(window));
    if (!set_position(device, window))
        return false;
    const SDL_DisplayID after = covering_display(window);
    SDL_SetNumberProperty(properties, scaled_display, after);
    if (after != before) {
        const float ratio = SDL_GetDisplayContentScale(after) / SDL_GetDisplayContentScale(before);
        SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_RESIZED, (int)((float)window->w * ratio),
                            (int)((float)window->h * ratio));
    }
    return true;
}

static void maximize_above_taskbar(SDL_VideoDevice* device, SDL_Window* window) {
    (void)device;
    const int taskbar = 48;
    SDL_Rect bounds;
    if (!SDL_GetDisplayBounds(covering_display(window), &bounds))
        return;
    SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_MAXIMIZED, 0, 0);
    SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_MOVED, bounds.x, bounds.y);
    SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_RESIZED, bounds.w, bounds.h - taskbar);
}

static void restore_floating(SDL_VideoDevice* device, SDL_Window* window) {
    (void)device;
    const SDL_Rect bounds = window->floating;
    SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_RESTORED, 0, 0);
    SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_MOVED, bounds.x, bounds.y);
    SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_RESIZED, bounds.w, bounds.h);
}

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_maximize(SDL_WindowID id) {
    return SDL_MaximizeWindow(SDL_GetWindowFromID(id)) ? 1 : 0;
}

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_add_scaled_display(float scale) {
    const char* driver = SDL_GetCurrentVideoDriver();
    if (driver == NULL || SDL_strcmp(driver, "offscreen") != 0)
        return 0;

    const SDL_DisplayMode* desktop = SDL_GetDesktopDisplayMode(SDL_GetPrimaryDisplay());
    if (desktop == NULL)
        return 0;
    const SDL_DisplayMode mode = {.format = desktop->format, .w = desktop->w, .h = desktop->h};
    SDL_VideoDisplay* added = SDL_GetVideoDisplay(SDL_AddBasicVideoDisplay(&mode));
    if (added == NULL || !SDL_AddFullscreenDisplayMode(added, &added->desktop_mode))
        return 0;
    SDL_SetDisplayContentScale(added, scale);

    SDL_VideoDevice* device = SDL_GetVideoDevice();
    device->SetWindowSize = resize_across_scales;
    device->SetWindowPosition = move_across_scales;
    device->MaximizeWindow = maximize_above_taskbar;
    device->RestoreWindow = restore_floating;
    return 1;
}

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_remove_display(int index) {
    int count = 0;
    SDL_DisplayID* displays = SDL_GetDisplays(&count);
    const bool found = displays != NULL && index >= 0 && index < count;
    if (found)
        SDL_DelVideoDisplay(displays[index], true);
    SDL_free(displays);
    return found ? 1 : 0;
}

KHAOZ_API void KHAOZ_CALL ke_platform_fixture_refuse_moves(void) { moves_refused = true; }

// SDL refuses a request that its driver does not implement.
KHAOZ_API void KHAOZ_CALL ke_platform_fixture_refuse_restores(void) { SDL_GetVideoDevice()->RestoreWindow = NULL; }

static const char pending_entry[] = "khaoz.fixture.pending_entry";
static const char pending_exit[] = "khaoz.fixture.pending_exit";
static const char enter_at_resize[] = "khaoz.fixture.enter_at_resize";
enum request_outcome {
    decline,
    accept_entry,
    timeout,
    disconnect,
    enter_on_resize,
    stall_entry,
    timeout_exit,
    stall_exit,
    refuse_before_sync
};
enum request_state { settled, pending, stalled };
static enum request_outcome request_result;

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_bordered(SDL_WindowID id) {
    return (SDL_GetWindowFlags(SDL_GetWindowFromID(id)) & SDL_WINDOW_BORDERLESS) == 0;
}

// The window reaching a request's state completes it, however late.
static bool complete_delivered(SDL_Window* window) {
    const bool fullscreen = (window->flags & SDL_WINDOW_FULLSCREEN) != 0;
    SDL_ClearProperty(SDL_GetWindowProperties(window), fullscreen ? pending_entry : pending_exit);
    return fullscreen;
}

static SDL_FullscreenResult defer_request(SDL_VideoDevice* device, SDL_Window* window, SDL_VideoDisplay* display,
                                          SDL_FullscreenOp operation) {
    (void)device;
    (void)display;
    if (operation == SDL_FULLSCREEN_OP_ENTER && request_result == refuse_before_sync) {
        SDL_SetError("Fullscreen request refused");
        return SDL_FULLSCREEN_FAILED;
    }

    const SDL_PropertiesID properties = SDL_GetWindowProperties(window);
    const bool fullscreen = complete_delivered(window);
    const bool leaving = operation == SDL_FULLSCREEN_OP_LEAVE;
    const char* opposite = leaving ? pending_entry : pending_exit;
    // A stalled request outlives its cancellation.
    if (SDL_GetNumberProperty(properties, opposite, settled) != stalled)
        SDL_ClearProperty(properties, opposite);
    if (fullscreen != leaving || (leaving && request_result != timeout_exit && request_result != stall_exit))
        return SDL_FULLSCREEN_SUCCEEDED;

    const enum request_outcome stall = leaving ? stall_exit : stall_entry;
    SDL_SetNumberProperty(properties, leaving ? pending_exit : pending_entry,
                          request_result == stall ? stalled : pending);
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

static bool settle_request(SDL_VideoDevice* device, SDL_Window* window) {
    const SDL_PropertiesID properties = SDL_GetWindowProperties(window);
    complete_delivered(window);
    const Sint64 exit_state = SDL_GetNumberProperty(properties, pending_exit, settled);
    const Sint64 entry_state = SDL_GetNumberProperty(properties, pending_entry, settled);
    if (exit_state == stalled || entry_state == stalled)
        return SDL_SetError("Fullscreen request stalled");
    if (exit_state != settled)
        return SDL_SetError("Window synchronization timed out");
    if (entry_state == settled)
        return true;
    if (during_sync != NULL) {
        const control_callback callback = during_sync;
        during_sync = NULL;
        callback();
    }
    // A timed-out request stays in flight until a cancellation drains it or the window delivers it.
    if (request_result == timeout || request_result == disconnect)
        return SDL_SetError("%s",
                            request_result == timeout ? "Window synchronization timed out" : "Display disconnected");
    SDL_ClearProperty(properties, pending_entry);
    if (request_result == enter_on_resize) {
        SDL_SetBooleanProperty(properties, enter_at_resize, true);
        if (device->SetWindowSize != finish_entry_during_resize) {
            original_resize = device->SetWindowSize;
            device->SetWindowSize = finish_entry_during_resize;
        }
        return SDL_SetError("Unresolved fullscreen entry");
    }
    if (request_result == accept_entry)
        return SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_ENTER_FULLSCREEN, 0, 0);
    return true;
}

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_defer_fullscreen_entry(int outcome) {
    const char* driver = SDL_GetCurrentVideoDriver();
    if (driver == NULL || SDL_strcmp(driver, "offscreen") != 0)
        return 0;

    SDL_VideoDevice* device = SDL_GetVideoDevice();
    request_result = (enum request_outcome)outcome;
    device->SetWindowFullscreen = defer_request;
    device->SyncWindow = settle_request;
    return 1;
}
