#include <ostream>
#include <string_view>

#include <SDL3/SDL.h>
#include <doctest/doctest.h>

namespace {
struct SdlSession {
    ~SdlSession() { SDL_Quit(); }
};
} // namespace

TEST_SUITE_BEGIN("platform");

TEST_CASE("OffscreenWindow") {
    {
        const SdlSession session;
        const SDL_InitFlags subsystems = SDL_INIT_VIDEO | SDL_INIT_EVENTS | SDL_INIT_GAMEPAD;
        REQUIRE(SDL_SetHintWithPriority(SDL_HINT_VIDEO_DRIVER, "offscreen", SDL_HINT_OVERRIDE));
        REQUIRE(SDL_Init(subsystems));

        const char* driver = SDL_GetCurrentVideoDriver();
        REQUIRE(driver != nullptr);
        CHECK(std::string_view(driver) == "offscreen");
        CHECK(SDL_WasInit(subsystems) == subsystems);

        SDL_Window* window = SDL_CreateWindow("KhaozEngine platform test", 64, 64, SDL_WINDOW_HIDDEN);
        REQUIRE(window != nullptr);
        SDL_PumpEvents();
        SDL_DestroyWindow(window);
    }
    CHECK(SDL_WasInit(0) == 0);
}

TEST_CASE("UnavailableVideoDriver") {
    const SdlSession session;
    REQUIRE(SDL_SetHintWithPriority(SDL_HINT_VIDEO_DRIVER, "khaoz-unavailable", SDL_HINT_OVERRIDE));

    SDL_ClearError();
    CHECK_FALSE(SDL_Init(SDL_INIT_VIDEO));
    CHECK(SDL_GetError()[0] != '\0');
    CHECK(SDL_WasInit(0) == 0);
}

TEST_SUITE_END();
