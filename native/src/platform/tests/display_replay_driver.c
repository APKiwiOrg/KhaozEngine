#include <video/SDL_sysvideo.h>

void ke_test_set_pixel_density(SDL_Window* window, float density) {
    SDL_GetVideoDisplayForWindow(window)->desktop_mode.pixel_density = density;
}

static void set_border(SDL_VideoDevice* device, SDL_Window* window, bool bordered) {
    (void)device;
    (void)window;
    (void)bordered;
}

void ke_test_accept_borders(void) { SDL_GetVideoDevice()->SetWindowBordered = set_border; }
