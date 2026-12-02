#pragma once

#include "khaoz/khaoz_platform.h"

#include <SDL3/SDL.h>
#include <doctest/doctest.h>

#include <array>
#include <memory>
#include <string_view>

namespace khaoz::platform::test {

struct Window {
    khaoz_platform_window* handle{};

    ~Window() {
        if (handle != nullptr) {
            khaoz_platform_result result{};
            khaoz_platform_window_destroy(handle, &result);
        }
    }

    void create(const char* title) {
        const khaoz_platform_window_settings settings{sizeof(settings), KHAOZ_PLATFORM_RECORD_VERSION, title, 64, 48};
        khaoz_platform_result result{};
        REQUIRE(khaoz_platform_window_create(&settings, &handle, &result) == KHAOZ_OK);
        REQUIRE(handle != nullptr);
    }

    SDL_WindowID route(std::string_view title) const {
        int count = 0;
        const std::unique_ptr<SDL_Window*, decltype(&SDL_free)> windows(SDL_GetWindows(&count), SDL_free);
        REQUIRE(windows != nullptr);
        for (int i = 0; i < count; ++i) {
            SDL_Window* window = windows.get()[i];
            if (title == SDL_GetWindowTitle(window))
                return SDL_GetWindowID(window);
        }
        FAIL("Missing replay window");
        return 0;
    }
};

template <size_t EventCapacity = 32> struct Batch {
    std::array<khaoz_platform_event, EventCapacity> events{};
    std::array<khaoz_platform_gamepad, 16> gamepads{};
    std::array<char, 96> text{};
    khaoz_platform_poll_result result{};

    khaoz_status poll(const Window& window, uint64_t id = 0) {
        const khaoz_platform_poll_request request{sizeof(request),
                                                  KHAOZ_PLATFORM_RECORD_VERSION,
                                                  id,
                                                  events.data(),
                                                  gamepads.data(),
                                                  text.data(),
                                                  static_cast<uint32_t>(events.size()),
                                                  static_cast<uint32_t>(gamepads.size()),
                                                  static_cast<uint32_t>(text.size())};
        return khaoz_platform_window_poll(window.handle, &request, &result);
    }
};

inline void select_driver(const char* name = "offscreen") {
    REQUIRE(SDL_SetHintWithPriority(SDL_HINT_VIDEO_DRIVER, name, SDL_HINT_OVERRIDE));
}

inline void pump() {
    khaoz_platform_result result{};
    REQUIRE(khaoz_platform_pump(&result) == KHAOZ_OK);
}

} // namespace khaoz::platform::test
