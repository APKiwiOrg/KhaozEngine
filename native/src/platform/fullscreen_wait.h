#pragma once

#include <SDL3/SDL_stdinc.h>

typedef int (*khaoz_wait_event)(void* context, Sint64 remaining);
typedef Uint64 (*khaoz_wait_clock)(void);

static inline bool khaoz_wait_for_configure(void* context, khaoz_wait_event dispatch, khaoz_wait_clock now,
                                            Uint64 deadline, const bool* configured) {
    while (!*configured) {
        const Uint64 current = now();
        if (current >= deadline || dispatch(context, (Sint64)(deadline - current)) <= 0)
            return false;
    }
    return true;
}
