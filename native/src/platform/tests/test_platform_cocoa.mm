#include "platform/platform_gestures_cocoa.hpp"
#include "platform_replay.hpp"
#if defined(KHAOZ_PLATFORM_WINDOW_LEASE)
#include "platform_lease.hpp"
#endif

#include <algorithm>
#include <span>

#import <QuartzCore/CAMetalLayer.h>
#import <QuartzCore/CATransaction.h>
#import <objc/runtime.h>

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

#if defined(KHAOZ_PLATFORM_WINDOW_LEASE)
using khaoz::platform::test::lease_request;
using khaoz::platform::test::request_lease;
using khaoz::platform::test::require_destroy_refused;

void select_background_cocoa() {
    REQUIRE(SDL_SetHintWithPriority(SDL_HINT_MAC_BACKGROUND_APP, "1", SDL_HINT_OVERRIDE));
    select_driver("cocoa");
}
#endif

NSWindow* cocoa_window(const Window& window) {
    khaoz_platform_native_handles handles{};
    REQUIRE(khaoz_platform_window_native_handles(window.handle, &handles) == KHAOZ_OK);
    REQUIRE(handles.kind == KHAOZ_PLATFORM_WINDOW_KIND_COCOA);
    REQUIRE(handles.window != nullptr);
    return (__bridge NSWindow*)handles.window;
}

using Monitor = NSEvent* (^)(NSEvent*);
NSMutableArray<Monitor>* monitor_blocks = nil;

} // namespace

@interface NSEvent (KhaozScrollRegistration)
+ (id)khaoz_recordLocalMonitorForEventsMatchingMask:(NSEventMask)mask handler:(Monitor)handler;
@end

@implementation NSEvent (KhaozScrollRegistration)
+ (id)khaoz_recordLocalMonitorForEventsMatchingMask:(NSEventMask)mask handler:(Monitor)handler {
    id token = [self khaoz_recordLocalMonitorForEventsMatchingMask:mask handler:handler];
    if (token != nil && (mask & NSEventMaskScrollWheel) != 0)
        [monitor_blocks addObject:[handler copy]];
    return token;
}
@end

namespace {

class CocoaScrollRegistration {
  public:
    CocoaScrollRegistration() {
        original_ = class_getClassMethod([NSEvent class], @selector(addLocalMonitorForEventsMatchingMask:handler:));
        capture_ =
            class_getClassMethod([NSEvent class], @selector(khaoz_recordLocalMonitorForEventsMatchingMask:handler:));
        REQUIRE(original_ != nullptr);
        REQUIRE(capture_ != nullptr);
        monitor_blocks = [NSMutableArray array];
        method_exchangeImplementations(original_, capture_);
    }

    ~CocoaScrollRegistration() {
        method_exchangeImplementations(original_, capture_);
        monitor_blocks = nil;
    }

  private:
    Method original_{};
    Method capture_{};
};

void admit_scroll(SDL_WindowID window) {
    SDL_Event admission{};
    admission.window.type = SDL_EVENT_WINDOW_FOCUS_GAINED;
    admission.window.windowID = window;
    REQUIRE(SDL_PeepEvents(&admission, 1, SDL_ADDEVENT, 0, 0) == 1);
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

            select_driver("khaoz-unavailable");
            const khaoz_platform_window_settings invalid_driver{
                sizeof(khaoz_platform_window_settings), KHAOZ_PLATFORM_RECORD_VERSION, "unavailable driver", 64, 48,
            };
            khaoz_platform_window* rejected = nullptr;
            khaoz_platform_result refusal{};
            REQUIRE(khaoz_platform_window_create(&invalid_driver, &rejected, &refusal) == KHAOZ_ERROR_UNSUPPORTED);
            CHECK(refusal.reason == KHAOZ_PLATFORM_REASON_NO_VIDEO_DRIVER);
            CHECK(rejected == nullptr);
            CHECK([defaults boolForKey:@"ApplePressAndHoldEnabled"] == YES);
            CHECK([defaults boolForKey:@"AppleMomentumScrollSupported"] == NO);

            {
                select_driver("offscreen,cocoa");
                Window headless;
                headless.create("headless driver preference control");
                REQUIRE(std::string_view(SDL_GetCurrentVideoDriver()) == "offscreen");
                CHECK([defaults boolForKey:@"ApplePressAndHoldEnabled"] == YES);
                CHECK([defaults boolForKey:@"AppleMomentumScrollSupported"] == NO);
            }

            select_driver("cocoa");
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
            const CocoaScrollRegistration registration;
            Window target;
            Window other;
            target.create("Cocoa scroll target");
            other.create("Cocoa scroll control");
            INFO("Cocoa local scroll monitor registration");
            const auto registered = monitor_blocks.count;
            REQUIRE(registered == 2);

            NSWindow* native = cocoa_window(target);
            admit_scroll(target.route("Cocoa scroll target"));
            admit_scroll(other.route("Cocoa scroll control"));
            NSEvent* event = scroll_event(native);
            const NSInteger event_number = event.windowNumber;
            const NSInteger target_number = native.windowNumber;
            const bool app_active = NSApp.active;
            const bool key_window = native.keyWindow;
            CAPTURE(event_number);
            CAPTURE(target_number);
            CAPTURE(app_active);
            CAPTURE(key_window);

            // AppKit's local monitor contract is for system-posted events. Drive the registered blocks directly.
            NSEvent* forwarded = event;
            for (Monitor handler in monitor_blocks) {
                forwarded = handler(forwarded);
                INFO("Cocoa local monitor forwarding");
                const bool original = forwarded == event;
                REQUIRE(original);
            }
            [native.contentView scrollWheel:forwarded];
            pump();

            Batch<> batch;
            REQUIRE(batch.poll(target) == KHAOZ_OK);
            const auto events = std::span(batch.events).first(batch.result.event_count);
            {
                INFO("Cocoa local monitor post and target queue");
                REQUIRE(std::ranges::count(events, uint32_t{KHAOZ_PLATFORM_EVENT_GESTURE},
                                           &khaoz_platform_event::kind) == 1);
            }
            const auto gesture =
                std::ranges::find(events, uint32_t{KHAOZ_PLATFORM_EVENT_GESTURE}, &khaoz_platform_event::kind);
            CHECK(gesture->code == KHAOZ_PLATFORM_GESTURE_WHEEL);
            CHECK(gesture->gesture_source == KHAOZ_PLATFORM_GESTURE_SOURCE_MACOS_NATIVE);
            CHECK(gesture->dy == static_cast<float>(event.scrollingDeltaY));
            const auto wheel =
                std::ranges::find(events, uint32_t{KHAOZ_PLATFORM_EVENT_WHEEL}, &khaoz_platform_event::kind);
            {
                INFO("SDL Cocoa responder wheel delivery");
                REQUIRE(wheel != events.end());
            }
            CHECK(wheel->code == KHAOZ_PLATFORM_WHEEL_NATIVE_GESTURE);
            CHECK(wheel->dy != 0.0f);

            INFO("Cocoa control window isolation");
            REQUIRE(batch.poll(other) == KHAOZ_OK);
            REQUIRE((batch.result.metrics.flags & uint32_t{KHAOZ_PLATFORM_WINDOW_FOCUSED}) != 0);
            CHECK(std::ranges::none_of(std::span(batch.events).first(batch.result.event_count), [](const auto& sample) {
                return sample.kind == KHAOZ_PLATFORM_EVENT_GESTURE || sample.kind == KHAOZ_PLATFORM_EVENT_WHEEL;
            }));
        }
    }

#if defined(KHAOZ_PLATFORM_WINDOW_LEASE)
    TEST_CASE("CocoaPlatformWindowServesDevicesOpenedBeforeItsFirstPump") {
        select_background_cocoa();
        @autoreleasepool {
            Window window;
            window.create("Cocoa lease");
            NSWindow* native = cocoa_window(window);
            NSView* view = native.contentView;
            NSResponder* next = view.nextResponder;
            const auto check_sdl_hosting = [&] {
                CHECK((native.contentView == view));
                CHECK((view.nextResponder == next));
                CHECK((view.layer == nil));
                CHECK_FALSE(view.wantsLayer);
            };
            check_sdl_hosting();
            {
                const auto attempt = request_lease(window.handle);
                REQUIRE(attempt.status == KHAOZ_OK);
                const auto target = attempt.lease->cocoa_target();
                CHECK(target.kind == khaoz::gpu::cocoa_target_kind::content_view);
                CHECK(target.target == (__bridge void*)view);
            }

            auto request = lease_request(window.handle);
            request.flags |= KHAOZ_GPU_WINDOW_ADMISSION_ONLY;
            khaoz_gpu_handle device = 1;
            REQUIRE(khaoz_gpu_device_create_windowed(&request, &device, nullptr) == KHAOZ_OK);
            CHECK(device == 0);
            check_sdl_hosting();

            request.flags = 0;
            khaoz_platform_result result{};
            for (int32_t open = 0; open < 2; ++open) {
                CAPTURE(open);
                khaoz_platform_metrics metrics{};
                REQUIRE(khaoz_platform_window_metrics(window.handle, &metrics, &result) == KHAOZ_OK);
                REQUIRE(khaoz_gpu_device_create_windowed(&request, &device, nullptr) == KHAOZ_OK);
                khaoz_gpu_presentation_snapshot presentation{};
                presentation.size = sizeof(presentation);
                presentation.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
                REQUIRE(khaoz_gpu_device_read_presentation(device, &presentation, nullptr) == KHAOZ_OK);
                CHECK(presentation.width == static_cast<uint32_t>(metrics.drawable_width));
                CHECK(presentation.height == static_cast<uint32_t>(metrics.drawable_height));

                CALayer* metal = view.layer;
                REQUIRE([metal isKindOfClass:[CAMetalLayer class]]);
                pump();
                [view updateLayer];
                REQUIRE(khaoz_platform_window_set_size(window.handle, 80 + open, 60, &result) == KHAOZ_OK);
                pump();
                REQUIRE(khaoz_platform_window_metrics(window.handle, &metrics, &result) == KHAOZ_OK);
                CHECK(metrics.bounds.width == 80 + open);
                CHECK((view.layer == metal));
                CHECK((native.contentView == view));
                CHECK((view.nextResponder == next));
                require_destroy_refused(window.handle);
                REQUIRE(khaoz_gpu_device_destroy(device, nullptr) == KHAOZ_OK);
                check_sdl_hosting();
            }
            CHECK(khaoz_platform_window_destroy(std::exchange(window.handle, nullptr), &result) == KHAOZ_OK);
        }
    }

    TEST_CASE("CocoaPlatformWindowServesDevicesOpenedAfterAPump") {
        select_background_cocoa();
        @autoreleasepool {
            Window window;
            window.create("Cocoa pumped lease");
            NSWindow* native = cocoa_window(window);
            NSView* view = native.contentView;
            const auto request = lease_request(window.handle);
            khaoz_platform_result result{};
            for (int32_t open = 0; open < 2; ++open) {
                CAPTURE(open);
                pump();
                // A pump can skip the display pass in which AppKit gives the view its layer.
                [native displayIfNeeded];
                [CATransaction flush];
                REQUIRE((view.layer != nil));
                REQUIRE_FALSE([view.layer isKindOfClass:[CAMetalLayer class]]);

                khaoz_gpu_handle device{};
                khaoz_gpu_refusal refusal{};
                const auto status = khaoz_gpu_device_create_windowed(&request, &device, &refusal);
                CAPTURE(refusal.reason);
                REQUIRE(status == KHAOZ_OK);
                CHECK([view.layer isKindOfClass:[CAMetalLayer class]]);
                require_destroy_refused(window.handle);
                REQUIRE(khaoz_gpu_device_destroy(device, nullptr) == KHAOZ_OK);
                CHECK_FALSE([view.layer isKindOfClass:[CAMetalLayer class]]);
                CHECK_FALSE(view.wantsLayer);
            }
            CHECK(khaoz_platform_window_destroy(std::exchange(window.handle, nullptr), &result) == KHAOZ_OK);
        }
    }
#endif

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
