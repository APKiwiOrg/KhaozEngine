#include <video/SDL_sysvideo.h>

void ke_test_set_pixel_density(SDL_Window* window, float density) {
    SDL_GetVideoDisplayForWindow(window)->desktop_mode.pixel_density = density;
}
