#include <SDL3/SDL.h>

int main(void) {
    const bool initialized = SDL_SetHintWithPriority(SDL_HINT_VIDEO_DRIVER, "offscreen", SDL_HINT_OVERRIDE) &&
                             SDL_Init(SDL_INIT_VIDEO | SDL_INIT_GAMEPAD);
    SDL_Quit();
    return initialized ? 0 : 1;
}
