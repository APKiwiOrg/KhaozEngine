#include "khaoz/khaoz_core.h"

#include <video/SDL_sysvideo.h>

typedef int(KHAOZ_CALL* message_box_reply)(uint32_t flags, const char* title, const char* text);

static message_box_reply reply;

static bool show(SDL_VideoDevice* device, const SDL_MessageBoxData* box, int* button) {
    (void)device;
    *button = box->buttons[0].buttonID;
    return reply(box->flags, box->title, box->message) != 0 || SDL_SetError("Message box refused");
}

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_message_box(message_box_reply stand_in) {
    const char* driver = SDL_GetCurrentVideoDriver();
    if (driver == NULL || SDL_strcmp(driver, "offscreen") != 0)
        return 0;
    reply = stand_in;
    SDL_GetVideoDevice()->ShowMessageBox = show;
    return 1;
}
