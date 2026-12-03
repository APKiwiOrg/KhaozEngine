#import <Cocoa/Cocoa.h>

#include <SDL3/SDL.h>

#include <stdio.h>

extern void SDL_SetMouseFocus(SDL_Window* window);
extern void SDL_SendMouseMotion(Uint64 timestamp, SDL_Window* window, SDL_MouseID mouseID, bool relative, float x,
                                float y);

@protocol CocoaFocusClickListener <NSObject>
- (void)setFocusClickPending:(NSInteger)button;
- (void)clearFocusClickPending:(NSInteger)button;
@end

static bool expect_motion(SDL_Window* window, SDL_MouseMotionEvent expected) {
    SDL_Event event;
    if (SDL_PeepEvents(&event, 1, SDL_GETEVENT, SDL_EVENT_MOUSE_MOTION, SDL_EVENT_MOUSE_MOTION) != 1) {
        fprintf(stderr, "Cocoa posted no motion for (%g, %g)\n", (double)expected.x, (double)expected.y);
        return false;
    }
    SDL_MouseMotionEvent actual = event.motion;
    if (actual.windowID == SDL_GetWindowID(window) && actual.x == expected.x && actual.y == expected.y &&
        actual.xrel == expected.xrel && actual.yrel == expected.yrel && !SDL_HasEvent(SDL_EVENT_MOUSE_MOTION)) {
        return true;
    }
    fprintf(stderr, "Expected Cocoa motion (%g, %g) with delta (%g, %g), got (%g, %g) with delta (%g, %g)\n",
            (double)expected.x, (double)expected.y, (double)expected.xrel, (double)expected.yrel, (double)actual.x,
            (double)actual.y, (double)actual.xrel, (double)actual.yrel);
    return false;
}

static bool replay_deferred_warp(SDL_Window* window) {
    NSWindow* cocoa = (__bridge NSWindow*)SDL_GetPointerProperty(SDL_GetWindowProperties(window),
                                                                 SDL_PROP_WINDOW_COCOA_WINDOW_POINTER, NULL);
    id<CocoaFocusClickListener> listener = (id<CocoaFocusClickListener>)cocoa.delegate;
    if (![listener respondsToSelector:@selector(setFocusClickPending:)] ||
        ![listener respondsToSelector:@selector(clearFocusClickPending:)]) {
        fprintf(stderr, "The Cocoa window has no focus-click listener\n");
        return false;
    }

    SDL_SetMouseFocus(window);
    SDL_FlushEvent(SDL_EVENT_MOUSE_MOTION);
    [listener setFocusClickPending:0];
    SDL_WarpMouseInWindow(window, 12, 15);
    if (SDL_HasEvent(SDL_EVENT_MOUSE_MOTION)) {
        fprintf(stderr, "Cocoa applied the warp while the focus click was pending\n");
        return false;
    }

    const SDL_MouseID global_mouse = 0;
    SDL_SendMouseMotion(0, window, global_mouse, false, 30, 31);
    if (!expect_motion(window, (SDL_MouseMotionEvent){.x = 30, .y = 31})) {
        return false;
    }
    SDL_SendMouseMotion(0, window, global_mouse, false, 33, 35);
    if (!expect_motion(window, (SDL_MouseMotionEvent){.x = 33, .y = 35, .xrel = 3, .yrel = 4})) {
        return false;
    }

    [listener clearFocusClickPending:0];
    if (!expect_motion(window, (SDL_MouseMotionEvent){.x = 12, .y = 15})) {
        return false;
    }
    SDL_SendMouseMotion(0, window, global_mouse, false, 16, 13);
    return expect_motion(window, (SDL_MouseMotionEvent){.x = 16, .y = 13, .xrel = 4, .yrel = -2});
}

int main(void) {
    const char* enabled = SDL_getenv("KE_NATIVE_COCOA_WARP_TESTS");
    if (!enabled || SDL_strcmp(enabled, "1") != 0) {
        fprintf(stderr, "The Cocoa cursor test requires explicit opt-in\n");
        return 1;
    }
    @autoreleasepool {
        if (!SDL_SetHintWithPriority(SDL_HINT_VIDEO_DRIVER, "cocoa", SDL_HINT_OVERRIDE) || !SDL_Init(SDL_INIT_VIDEO)) {
            fprintf(stderr, "Could not initialize SDL Cocoa: %s\n", SDL_GetError());
            return 1;
        }
        SDL_FPoint original;
        SDL_GetGlobalMouseState(&original.x, &original.y);
        SDL_Window* window = SDL_CreateWindow("Deferred Cocoa warp replay", 80, 80, SDL_WINDOW_HIDDEN);
        if (!window) {
            fprintf(stderr, "Could not create the hidden Cocoa window: %s\n", SDL_GetError());
            SDL_Quit();
            return 1;
        }
        const bool passed = replay_deferred_warp(window);
        SDL_DestroyWindow(window);
        SDL_WarpMouseGlobal(original.x, original.y);
        SDL_Quit();
        return passed ? 0 : 1;
    }
}
