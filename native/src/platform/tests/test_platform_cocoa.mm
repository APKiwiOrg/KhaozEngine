#include "khaoz/khaoz_platform.h"

#include <SDL3/SDL.h>
#include <doctest/doctest.h>

#import <AppKit/AppKit.h>

TEST_SUITE("platform") {
    TEST_CASE("CocoaInputPreferences") {
        const char* driver = SDL_getenv("KE_NATIVE_DESKTOP_TEST_DRIVER");
        REQUIRE(SDL_SetHintWithPriority(SDL_HINT_VIDEO_DRIVER, driver != nullptr ? driver : "offscreen",
                                        SDL_HINT_OVERRIDE));
        @autoreleasepool {
            if (driver != nullptr && SDL_getenv("KE_NATIVE_COCOA_EXISTING_APP") != nullptr) {
                const bool created = [NSApplication sharedApplication] != nil;
                REQUIRE(created);
            }

            NSUserDefaults* defaults = [NSUserDefaults standardUserDefaults];
            [defaults setVolatileDomain:@{
                @"ApplePressAndHoldEnabled" : @YES,
                @"AppleMomentumScrollSupported" : @NO,
                @"KhaozPlatformTestSetting" : @YES,
            }
                                forName:NSArgumentDomain];

            const khaoz_platform_window_settings settings{sizeof(settings), KHAOZ_PLATFORM_RECORD_VERSION,
                                                          "Cocoa input preferences", 64, 48};
            khaoz_platform_window* window = nullptr;
            khaoz_platform_result result{};
            REQUIRE(khaoz_platform_window_create(&settings, &window, &result) == KHAOZ_OK);
            CHECK([defaults boolForKey:@"ApplePressAndHoldEnabled"] == NO);
            CHECK([defaults boolForKey:@"AppleMomentumScrollSupported"] == YES);
            CHECK([defaults boolForKey:@"KhaozPlatformTestSetting"] == YES);
            CHECK(khaoz_platform_window_destroy(window, &result) == KHAOZ_OK);
        }
    }
}
