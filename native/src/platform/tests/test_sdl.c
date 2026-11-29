#include <SDL3/SDL.h>

#include <stdio.h>
#include <string.h>

static int fail(const char* operation) {
    fprintf(stderr, "%s: %s\n", operation, SDL_GetError());
    SDL_Quit();
    return 1;
}

static int offscreen_window(void) {
    const SDL_InitFlags subsystems = SDL_INIT_VIDEO | SDL_INIT_EVENTS | SDL_INIT_GAMEPAD;
    if (!SDL_SetHintWithPriority(SDL_HINT_VIDEO_DRIVER, "offscreen", SDL_HINT_OVERRIDE) || !SDL_Init(subsystems)) {
        return fail("Initialize offscreen SDL");
    }

    const char* driver = SDL_GetCurrentVideoDriver();
    if (driver == NULL || strcmp(driver, "offscreen") != 0 || SDL_WasInit(subsystems) != subsystems) {
        return fail("Check offscreen driver and initialized subsystems");
    }

    SDL_Window* window = SDL_CreateWindow("KhaozEngine platform test", 64, 64, SDL_WINDOW_HIDDEN);
    if (window == NULL) {
        return fail("Create hidden window");
    }
    SDL_PumpEvents();
    SDL_DestroyWindow(window);

    SDL_Quit();
    return SDL_WasInit(0) == 0 ? 0 : fail("Check SDL shutdown");
}

static int unavailable_driver(void) {
    if (!SDL_SetHintWithPriority(SDL_HINT_VIDEO_DRIVER, "khaoz-unavailable", SDL_HINT_OVERRIDE)) {
        return fail("Request unavailable video driver");
    }

    SDL_ClearError();
    if (SDL_Init(SDL_INIT_VIDEO) || SDL_GetError()[0] == '\0' || SDL_WasInit(0) != 0) {
        return fail("Check unavailable driver refusal");
    }
    SDL_Quit();
    return 0;
}

int main(int argc, char** argv) {
    if (argc == 2 && strcmp(argv[1], "offscreen") == 0) {
        return offscreen_window();
    }
    if (argc == 2 && strcmp(argv[1], "unavailable") == 0) {
        return unavailable_driver();
    }
    return 2;
}
