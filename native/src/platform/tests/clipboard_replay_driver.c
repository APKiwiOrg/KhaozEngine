#include <video/SDL_sysvideo.h>

static void* fail_read(SDL_VideoDevice* device, const char* mime_type, size_t* size) {
    (void)device;
    (void)mime_type;
    *size = 0;
    SDL_SetError("Simulated clipboard transport failure");
    return NULL;
}

void ke_test_inject_clipboard_read_fault(void) { SDL_GetVideoDevice()->GetClipboardData = fail_read; }
