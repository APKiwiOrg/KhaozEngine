#include "khaoz/khaoz_core.h"

#include <events/SDL_keyboard_c.h>
#include <events/SDL_windowevents_c.h>
#include <video/SDL_sysvideo.h>

// Follows SDL's X11 driver, where the window manager answers a state request at a sync or later. SDL holds one position
// and one size for a restore it still waits for, and stops waiting when a sync times out.
enum manager_reply { answers, answers_late, ignores_minimize, returns_maximized };
static struct {
    enum manager_reply reply;
    bool minimize_asked;
    bool restore_asked;
    bool restore_awaited;
    bool position_held;
    bool size_held;
} manager;

static const int panel = 32;

// A framed window never gets higher than this. Zero is no limit.
static int work_height;

static int framed_height(const SDL_Window* window, int height) {
    const bool framed = (window->flags & SDL_WINDOW_BORDERLESS) == 0;
    return framed && work_height > 0 ? SDL_min(height, work_height) : height;
}

static bool maximized(const SDL_Window* window) { return (window->flags & SDL_WINDOW_MAXIMIZED) != 0; }

static bool display_bounds(const SDL_Rect* area, SDL_Rect* bounds) {
    return SDL_GetDisplayBounds(SDL_GetDisplayForRect(area), bounds);
}

// The panel holds a window off the top edge unless the window covers its display.
static void place(SDL_Window* window, int x, int y) {
    const SDL_Rect area = {x, y, window->w, window->h};
    SDL_Rect bounds;
    if (display_bounds(&area, &bounds) && (window->w < bounds.w || window->h < bounds.h))
        y = SDL_max(y, bounds.y + panel);
    SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_MOVED, x, y);
}

static void answer(SDL_Window* window) {
    if (manager.minimize_asked)
        SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_MINIMIZED, 0, 0);
    manager.minimize_asked = false;
    if (!manager.restore_asked)
        return;

    const SDL_Rect floating = window->floating;
    const SDL_Rect held = window->pending;
    SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_RESTORED, 0, 0);
    SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_MOVED, floating.x, floating.y);
    SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_RESIZED, floating.w, floating.h);
    if (manager.position_held)
        place(window, held.x, held.y);
    if (manager.size_held)
        SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_RESIZED, held.w, held.h);
    manager.restore_asked = manager.restore_awaited = manager.position_held = manager.size_held = false;
}

// An X11 window manager that takes a turn for each answer and puts the frame around the window where the window is. SDL
// places a window by the frame it knows, which is none after borderless until the frame is back, and none after
// fullscreen until everything else is answered.
enum turn_kind { frame_turn, place_turn, size_turn, put_back_turn };
struct turn {
    enum turn_kind kind;
    int x;
    int y;
};
static struct {
    bool on;
    bool takes_size;
    bool tells_frame;
    SDL_Point frame;
    SDL_Point known;
    struct turn next[16];
    int count;
} turns;

static void hold_turn(enum turn_kind kind, int x, int y) {
    if (turns.on && turns.count < (int)SDL_arraysize(turns.next))
        turns.next[turns.count++] = (struct turn){kind, x, y};
}

static void tell_frame(void) {
    if (turns.tells_frame)
        turns.known = turns.frame;
}

// X11 reports the end of fullscreen before the new bounds, and SDL's sync then ends with the display's bounds. A
// request made in between reaches the window manager after it has put the window back.
static struct {
    bool leaving;
    bool bounds_owed;
    bool was_maximized;
    bool at_once;
    SDL_Rect bounds;
} fullscreen;

static void enter_fullscreen(SDL_Window* window) {
    SDL_Rect covered;
    fullscreen.was_maximized = maximized(window);
    fullscreen.bounds = (SDL_Rect){window->x, window->y, window->w, window->h};
    if (!display_bounds(&fullscreen.bounds, &covered))
        return;
    SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_RESTORED, 0, 0);
    SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_ENTER_FULLSCREEN, 0, 0);
    SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_MOVED, covered.x, covered.y);
    SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_RESIZED, covered.w, covered.h);
}

static void put_back(SDL_Window* window) {
    if (!fullscreen.bounds_owed)
        return;
    fullscreen.bounds_owed = false;
    if (fullscreen.was_maximized)
        SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_MAXIMIZED, 0, 0);
    SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_MOVED, fullscreen.bounds.x, fullscreen.bounds.y);
    SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_RESIZED, fullscreen.bounds.w, fullscreen.bounds.h);
}

static void leave_fullscreen(SDL_Window* window) {
    fullscreen.leaving = false;
    fullscreen.bounds_owed = true;
    turns.known = (SDL_Point){0, 0};
    hold_turn(put_back_turn, 0, 0);
    SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_LEAVE_FULLSCREEN, 0, 0);
    SDL_UpdateFullscreenMode(window, SDL_FULLSCREEN_OP_LEAVE, false);
    if (fullscreen.at_once)
        put_back(window);
}

static SDL_FullscreenResult request_fullscreen(SDL_VideoDevice* device, SDL_Window* window, SDL_VideoDisplay* display,
                                               SDL_FullscreenOp operation) {
    (void)device;
    (void)display;
    const bool active = (window->flags & SDL_WINDOW_FULLSCREEN) != 0;
    fullscreen.leaving = active && operation == SDL_FULLSCREEN_OP_LEAVE;
    if (!active && operation != SDL_FULLSCREEN_OP_LEAVE)
        enter_fullscreen(window);
    return fullscreen.leaving ? SDL_FULLSCREEN_PENDING : SDL_FULLSCREEN_SUCCEEDED;
}

static bool take_turn(SDL_Window* window) {
    if (turns.count == 0) {
        tell_frame();
        return false;
    }
    const struct turn turn = turns.next[0];
    SDL_memmove(&turns.next[0], &turns.next[1], (size_t)--turns.count * sizeof(turns.next[0]));
    if (turn.kind == frame_turn) {
        turns.frame = (SDL_Point){turn.x, turn.y};
        tell_frame();
        SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_MOVED, window->x + turn.x, window->y + turn.y);
        SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_RESIZED, window->w, framed_height(window, window->h));
    } else if (turn.kind == place_turn)
        SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_MOVED, turn.x + turns.frame.x, turn.y + turns.frame.y);
    else if (turn.kind == put_back_turn)
        put_back(window);
    else if (turns.takes_size)
        SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_RESIZED, turn.x, framed_height(window, turn.y));
    return true;
}

static void request_border(SDL_VideoDevice* device, SDL_Window* window, bool bordered) {
    (void)device;
    (void)window;
    if (bordered)
        hold_turn(frame_turn, 4, 30);
    else
        turns.frame = turns.known = (SDL_Point){0, 0};
}

static bool request_position(SDL_VideoDevice* device, SDL_Window* window) {
    (void)device;
    if (turns.on)
        hold_turn(place_turn, window->pending.x - turns.known.x, window->pending.y - turns.known.y);
    else if (fullscreen.bounds_owed) {
        if (!fullscreen.was_maximized) {
            fullscreen.bounds.x = window->pending.x;
            fullscreen.bounds.y = window->pending.y;
        }
    } else if (maximized(window))
        manager.position_held |= manager.restore_awaited;
    else
        place(window, window->pending.x, window->pending.y);
    return true;
}

static void request_size(SDL_VideoDevice* device, SDL_Window* window) {
    (void)device;
    if (turns.on)
        hold_turn(size_turn, window->pending.w, window->pending.h);
    else if (fullscreen.bounds_owed) {
        if (!fullscreen.was_maximized) {
            fullscreen.bounds.w = window->pending.w;
            fullscreen.bounds.h = window->pending.h;
        }
    } else if (!maximized(window))
        SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_RESIZED, window->pending.w,
                            framed_height(window, window->pending.h));
    else if (manager.restore_awaited)
        manager.size_held = true;
    else
        window->last_size_pending = false;
}

static void maximize_below_panel(SDL_VideoDevice* device, SDL_Window* window) {
    (void)device;
    const SDL_Rect area = {window->x, window->y, window->w, window->h};
    SDL_Rect bounds;
    if (!display_bounds(&area, &bounds))
        return;
    SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_MAXIMIZED, 0, 0);
    SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_MOVED, bounds.x, bounds.y + panel);
    SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_RESIZED, bounds.w, bounds.h - panel);
}

static void request_minimize(SDL_VideoDevice* device, SDL_Window* window) {
    (void)device;
    (void)window;
    manager.minimize_asked = true;
}

// SDL's own restore waits for a minimize that is still on its way, and activates the window whatever its state.
static void request_restore(SDL_VideoDevice* device, SDL_Window* window) {
    (void)device;
    if (manager.minimize_asked && manager.reply != ignores_minimize)
        answer(window);
    if ((window->flags & (SDL_WINDOW_MAXIMIZED | SDL_WINDOW_MINIMIZED)) != 0)
        manager.restore_asked = manager.restore_awaited = true;
    SDL_SetKeyboardFocus(window);
}

static bool sync_window(SDL_VideoDevice* device, SDL_Window* window) {
    (void)device;
    if (fullscreen.leaving) {
        leave_fullscreen(window);
        return true;
    }
    // The fullscreen state ends the wait for a restore, whoever asked for it.
    if ((window->flags & SDL_WINDOW_FULLSCREEN) != 0)
        manager.restore_asked = manager.restore_awaited = manager.position_held = manager.size_held = false;
    // xfwm4 reports the new WM_STATE first. SDL then takes the maximized state for a restore it still waits for.
    const bool misread = manager.reply == returns_maximized && (window->flags & SDL_WINDOW_MINIMIZED) != 0;
    const bool ignored = manager.reply == ignores_minimize && manager.minimize_asked;
    if (misread && manager.restore_asked) {
        manager.restore_asked = false;
        SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_RESTORED, 0, 0);
        maximize_below_panel(device, window);
    }
    if (misread || ignored || (manager.reply == answers_late && manager.restore_asked)) {
        manager.minimize_asked = manager.restore_awaited = false;
        return SDL_SetError("Window synchronization timed out");
    }
    answer(window);
    return true;
}

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_follow_window_manager(int reply) {
    const char* driver = SDL_GetCurrentVideoDriver();
    if (driver == NULL || SDL_strcmp(driver, "offscreen") != 0)
        return 0;

    manager.reply = (enum manager_reply)reply;
    SDL_VideoDevice* device = SDL_GetVideoDevice();
    device->SetWindowPosition = request_position;
    device->SetWindowSize = request_size;
    device->MaximizeWindow = maximize_below_panel;
    device->MinimizeWindow = request_minimize;
    device->RestoreWindow = request_restore;
    device->SyncWindow = sync_window;
    return 1;
}

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_answer_requests(SDL_WindowID id) {
    SDL_Window* window = SDL_GetWindowFromID(id);
    if (window == NULL)
        return 0;
    answer(window);
    put_back(window);
    while (take_turn(window)) {
    }
    return 1;
}

KHAOZ_API void KHAOZ_CALL ke_platform_fixture_tells_frame(int tells) { turns.tells_frame = tells != 0; }

KHAOZ_API void KHAOZ_CALL ke_platform_fixture_answer_in_turns(int takes_size) {
    turns.takes_size = takes_size != 0;
    if (turns.on)
        return;
    turns.on = true;
    turns.frame = (SDL_Point){4, 30};
    tell_frame();
    SDL_GetVideoDevice()->SetWindowBordered = request_border;
}

KHAOZ_API void KHAOZ_CALL ke_platform_fixture_cut_height(int height) { work_height = height; }

// AppKit moves a window that gets its frame while it fills the display below the menu bar, and calls it zoomed.
static void frame_and_zoom(SDL_VideoDevice* device, SDL_Window* window, bool bordered) {
    const SDL_Rect area = {window->x, window->y, window->w, window->h};
    SDL_Rect bounds;
    if (bordered && display_bounds(&area, &bounds) && window->w >= bounds.w && window->h >= bounds.h)
        maximize_below_panel(device, window);
}

KHAOZ_API void KHAOZ_CALL ke_platform_fixture_zoom_when_framed(void) {
    SDL_GetVideoDevice()->SetWindowBordered = frame_and_zoom;
}

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_answer_next(SDL_WindowID id) {
    return take_turn(SDL_GetWindowFromID(id)) ? 1 : 0;
}

KHAOZ_API void KHAOZ_CALL ke_platform_fixture_report_exit_first(void) {
    SDL_VideoDevice* device = SDL_GetVideoDevice();
    device->SetWindowFullscreen = request_fullscreen;
    device->device_caps |= (Uint32)VIDEO_DEVICE_CAPS_SENDS_FULLSCREEN_DIMENSIONS;
}

// Windows has the window back, and maximized again, before the call returns.
KHAOZ_API void KHAOZ_CALL ke_platform_fixture_put_back_at_once(void) { fullscreen.at_once = true; }

KHAOZ_API void KHAOZ_CALL ke_platform_fixture_enter_system_fullscreen(SDL_WindowID id) {
    enter_fullscreen(SDL_GetWindowFromID(id));
}

KHAOZ_API void KHAOZ_CALL ke_platform_fixture_leave_system_fullscreen(SDL_WindowID id) {
    leave_fullscreen(SDL_GetWindowFromID(id));
}

static void hold_bounds(const SDL_Window* window) {
    fullscreen.bounds_owed = true;
    fullscreen.was_maximized = false;
    fullscreen.bounds = (SDL_Rect){window->x, window->y, window->w, window->h};
}

// Every size and position asked for from here on reaches the window with the next answer.
KHAOZ_API void KHAOZ_CALL ke_platform_fixture_hold_bounds(SDL_WindowID id) { hold_bounds(SDL_GetWindowFromID(id)); }

// The window manager has the window maximized but says so only with the next answer. Requests made before that are
// lost.
KHAOZ_API void KHAOZ_CALL ke_platform_fixture_hold_maximized(SDL_WindowID id) {
    hold_bounds(SDL_GetWindowFromID(id));
    fullscreen.was_maximized = true;
}

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_focused(SDL_WindowID id) {
    return (SDL_GetWindowFlags(SDL_GetWindowFromID(id)) & SDL_WINDOW_INPUT_FOCUS) != 0;
}
