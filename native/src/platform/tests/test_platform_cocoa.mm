#include "platform/platform_gestures_cocoa.hpp"
#include "platform_replay.hpp"

#include <algorithm>
#include <span>

extern "C" bool SDL_SetKeyboardFocus(SDL_Window* window);

namespace {
using khaoz::platform::test::Batch;
using khaoz::platform::test::pump;
using khaoz::platform::test::select_driver;
using khaoz::platform::test::Window;

void require_hosted_cocoa() {
    const char* driver = SDL_getenv("KE_NATIVE_DESKTOP_TEST_DRIVER");
    REQUIRE(driver != nullptr);
    REQUIRE(std::string_view(driver) == "cocoa");
    select_driver("cocoa");
}

NSWindow* cocoa_window(const Window& window) {
    khaoz_platform_native_handles handles{};
    REQUIRE(khaoz_platform_window_native_handles(window.handle, &handles) == KHAOZ_OK);
    REQUIRE(handles.kind == KHAOZ_PLATFORM_WINDOW_KIND_COCOA);
    REQUIRE(handles.window != nullptr);
    return (__bridge NSWindow*)handles.window;
}

NSEvent* scroll_event(NSWindow* window) {
    CGEventRef raw = CGEventCreateScrollWheelEvent2(nullptr, kCGScrollEventUnitLine, 1, 2, 0, 0);
    REQUIRE(raw != nullptr);
    CGEventSetFlags(raw, 0);
    const NSRect frame = window.frame;
    const NSPoint screen = [window convertPointToScreen:NSMakePoint(16, 20)];
    const CGFloat top = NSMaxY(NSScreen.screens.firstObject.frame);
    CGEventSetLocation(raw, CGPointMake(screen.x - NSMinX(frame), top - screen.y + NSMinY(frame)));
    CGEventSetIntegerValueField(raw, kCGMouseEventWindowUnderMousePointer, window.windowNumber);
    CGEventSetIntegerValueField(raw, kCGMouseEventWindowUnderMousePointerThatCanHandleThisEvent, window.windowNumber);
    NSEvent* event = [NSEvent eventWithCGEvent:raw];
    CFRelease(raw);
    const bool created = event != nil;
    REQUIRE(created);
    // Quartz synthesis supplies the window number but does not attach the AppKit window.
    if (event.window == nil)
        [event setValue:window forKey:@"_window"];
    const bool targeted = event.window == window;
    REQUIRE(targeted);
    return event;
}
} // namespace

TEST_SUITE("platform") {
    TEST_CASE("CocoaInputPreferences") {
        require_hosted_cocoa();
        @autoreleasepool {
            if (SDL_getenv("KE_NATIVE_COCOA_EXISTING_APP") != nullptr) {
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

            Window window;
            window.create("Cocoa input preferences");
            CHECK([defaults boolForKey:@"ApplePressAndHoldEnabled"] == NO);
            CHECK([defaults boolForKey:@"AppleMomentumScrollSupported"] == YES);
            CHECK([defaults boolForKey:@"KhaozPlatformTestSetting"] == YES);
            khaoz_platform_result result{};
            REQUIRE(khaoz_platform_window_destroy(window.handle, &result) == KHAOZ_OK);
            window.handle = nullptr;
        }
    }

    TEST_CASE("CocoaGestureDelivery") {
        require_hosted_cocoa();
        @autoreleasepool {
            Window target;
            Window other;
            target.create("Cocoa scroll target");
            other.create("Cocoa scroll control");
            NSWindow* native = cocoa_window(target);
            khaoz_platform_result status{};
            REQUIRE(khaoz_platform_window_show(other.handle, 0, &status) == KHAOZ_OK);
            REQUIRE(khaoz_platform_window_show(target.handle, 1, &status) == KHAOZ_OK);
            pump();

            REQUIRE(SDL_SetKeyboardFocus(SDL_GetWindowFromID(target.route("Cocoa scroll target"))));
            // Admit gesture records for both queues so a monitor posting to the wrong window remains observable.
            SDL_Event admission{};
            admission.window.type = SDL_EVENT_WINDOW_FOCUS_GAINED;
            admission.window.windowID = other.route("Cocoa scroll control");
            REQUIRE(SDL_PeepEvents(&admission, 1, SDL_ADDEVENT, 0, 0) == 1);
            NSEvent* event = scroll_event(native);
            [NSApp postEvent:event atStart:YES];
            pump();

            Batch<> batch;
            REQUIRE(batch.poll(target) == KHAOZ_OK);
            const auto events = std::span(batch.events).first(batch.result.event_count);
            REQUIRE(std::ranges::count(events, uint32_t{KHAOZ_PLATFORM_EVENT_GESTURE}, &khaoz_platform_event::kind) ==
                    1);
            const auto gesture =
                std::ranges::find(events, uint32_t{KHAOZ_PLATFORM_EVENT_GESTURE}, &khaoz_platform_event::kind);
            CHECK(gesture->code == KHAOZ_PLATFORM_GESTURE_WHEEL);
            CHECK(gesture->gesture_source == KHAOZ_PLATFORM_GESTURE_SOURCE_MACOS_NATIVE);
            CHECK(gesture->dy == static_cast<float>(event.scrollingDeltaY));
            const auto wheel =
                std::ranges::find(events, uint32_t{KHAOZ_PLATFORM_EVENT_WHEEL}, &khaoz_platform_event::kind);
            REQUIRE(wheel != events.end());
            CHECK(wheel->code == KHAOZ_PLATFORM_WHEEL_NATIVE_GESTURE);
            CHECK(wheel->dy != 0.0f);

            REQUIRE(batch.poll(other) == KHAOZ_OK);
            REQUIRE((batch.result.metrics.flags & uint32_t{KHAOZ_PLATFORM_WINDOW_FOCUSED}) != 0);
            CHECK(std::ranges::none_of(std::span(batch.events).first(batch.result.event_count), [](const auto& sample) {
                return sample.kind == KHAOZ_PLATFORM_EVENT_GESTURE || sample.kind == KHAOZ_PLATFORM_EVENT_WHEEL;
            }));
        }
    }

    TEST_CASE("CocoaGestureNormalization") {
        using khaoz::platform::CocoaGestureInput;
        using khaoz::platform::normalize_cocoa_gesture;

        const CocoaGestureInput input{
            .type = NSEventTypeScrollWheel,
            .location = NSMakePoint(8, 10),
            .content_height = 48,
            .modifiers = NSEventModifierFlagCommand,
            .phase = NSEventPhaseBegan,
            .momentum = NSEventPhaseChanged,
            .dx = 0.25,
            .dy = -0.75,
            .precise = true,
        };
        const auto scroll = normalize_cocoa_gesture(input);
        CHECK(scroll.code == KHAOZ_PLATFORM_GESTURE_PRECISE_SCROLL);
        CHECK(scroll.gesture_phase == KHAOZ_PLATFORM_GESTURE_PHASE_CHANGED);
        CHECK(scroll.gesture_source == KHAOZ_PLATFORM_GESTURE_SOURCE_MACOS_NATIVE);
        CHECK(scroll.momentum == 1u);
        CHECK(scroll.modifiers == KHAOZ_PLATFORM_MOD_SUPER);
        CHECK(scroll.x == 8.0f);
        CHECK(scroll.y == 38.0f);
        CHECK(scroll.dx == 0.25f);
        CHECK(scroll.dy == -0.75f);

        const auto magnify = normalize_cocoa_gesture({
            .type = NSEventTypeMagnify,
            .phase = NSEventPhaseEnded,
            .magnification = 0.25,
        });
        CHECK(magnify.code == KHAOZ_PLATFORM_GESTURE_MAGNIFY);
        CHECK(magnify.gesture_source == KHAOZ_PLATFORM_GESTURE_SOURCE_MACOS_NATIVE);
        CHECK(magnify.gesture_phase == KHAOZ_PLATFORM_GESTURE_PHASE_ENDED);
        CHECK(magnify.scale_factor == 1.25f);
        CHECK(magnify.momentum == 0u);
    }
}
