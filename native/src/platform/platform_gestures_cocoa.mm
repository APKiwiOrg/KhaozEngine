#include "platform_gestures.hpp"

#import <AppKit/AppKit.h>

@interface KhaozGestureMonitor : NSObject {
  @public
    khaoz::platform::GestureHook* hook;
    id token;
}
@end

@implementation KhaozGestureMonitor
@end

namespace khaoz::platform {
namespace {

uint32_t phase(NSEventPhase flags) {
    if ((flags & NSEventPhaseCancelled) != 0)
        return KHAOZ_PLATFORM_GESTURE_PHASE_CANCELLED;
    if ((flags & NSEventPhaseEnded) != 0)
        return KHAOZ_PLATFORM_GESTURE_PHASE_ENDED;
    if ((flags & (NSEventPhaseBegan | NSEventPhaseMayBegin)) != 0)
        return KHAOZ_PLATFORM_GESTURE_PHASE_BEGAN;
    if ((flags & (NSEventPhaseStationary | NSEventPhaseChanged)) != 0)
        return KHAOZ_PLATFORM_GESTURE_PHASE_CHANGED;
    return KHAOZ_PLATFORM_GESTURE_PHASE_NONE;
}

khaoz_platform_event sample_event(NSWindow* window, NSEvent* event) {
    khaoz_platform_event sample{};
    const NSPoint position = event.locationInWindow;
    sample.x = static_cast<float>(position.x);
    sample.y = static_cast<float>(NSHeight(window.contentView.bounds) - position.y);
    const auto modifiers = event.modifierFlags;
    if ((modifiers & NSEventModifierFlagControl) != 0)
        sample.modifiers |= KHAOZ_PLATFORM_MOD_CONTROL;
    if ((modifiers & NSEventModifierFlagCommand) != 0)
        sample.modifiers |= KHAOZ_PLATFORM_MOD_SUPER;
    if ((modifiers & NSEventModifierFlagShift) != 0)
        sample.modifiers |= KHAOZ_PLATFORM_MOD_SHIFT;
    if ((modifiers & NSEventModifierFlagOption) != 0)
        sample.modifiers |= KHAOZ_PLATFORM_MOD_ALT;

    if (event.type == NSEventTypeMagnify) {
        sample.code = KHAOZ_PLATFORM_GESTURE_MAGNIFY;
        sample.gesture_source = KHAOZ_PLATFORM_GESTURE_SOURCE_MACOS_NATIVE;
        sample.gesture_phase = phase(event.phase);
        sample.scale_factor = static_cast<float>(1.0 + event.magnification);
    } else {
        const bool precise = event.hasPreciseScrollingDeltas != NO;
        const auto momentum = event.momentumPhase;
        const bool command = (modifiers & (NSEventModifierFlagControl | NSEventModifierFlagCommand)) != 0;
        sample.code = precise ? KHAOZ_PLATFORM_GESTURE_PRECISE_SCROLL : KHAOZ_PLATFORM_GESTURE_WHEEL;
        sample.gesture_source = !precise && command ? KHAOZ_PLATFORM_GESTURE_SOURCE_MODIFIER_WHEEL_COMPATIBILITY
                                                    : KHAOZ_PLATFORM_GESTURE_SOURCE_MACOS_NATIVE;
        sample.gesture_phase = phase(momentum != NSEventPhaseNone ? momentum : event.phase);
        sample.momentum = momentum != NSEventPhaseNone ? 1u : 0u;
        sample.dx = static_cast<float>(event.scrollingDeltaX);
        sample.dy = static_cast<float>(event.scrollingDeltaY);
        sample.scale_factor = 1.0f;
    }
    return sample;
}

} // namespace

void GestureHook::install_os() {
    auto* window = (__bridge NSWindow*)SDL_GetPointerProperty(SDL_GetWindowProperties(window_),
                                                              SDL_PROP_WINDOW_COCOA_WINDOW_POINTER, nullptr);
    @try {
        if (window != nil) {
            auto* monitor = [[KhaozGestureMonitor alloc] init];
            monitor->hook = this;
            __weak KhaozGestureMonitor* weak_monitor = monitor;
            __weak NSWindow* weak_window = window;
            monitor->token =
                [NSEvent addLocalMonitorForEventsMatchingMask:NSEventMaskScrollWheel | NSEventMaskMagnify
                                                      handler:^NSEvent*(NSEvent* event) {
                                                        auto* state = weak_monitor;
                                                        if (state != nil && state->hook != nullptr &&
                                                            event.window == weak_window) {
                                                            @try {
                                                                state->hook->post(sample_event(event.window, event));
                                                            } @catch (NSException*) {
                                                                state->hook->record_failure(
                                                                    KHAOZ_PLATFORM_GESTURE_FAILURE_CALLBACK);
                                                            }
                                                        }
                                                        return event;
                                                      }];
            if (monitor->token != nil)
                hook_ = (__bridge_retained void*)monitor;
        }
    } @catch (NSException*) {
        record_failure(KHAOZ_PLATFORM_GESTURE_FAILURE_INSTALL);
    }
    if (!installed())
        record_failure(KHAOZ_PLATFORM_GESTURE_FAILURE_INSTALL);
}

bool GestureHook::detach_os() {
    auto* monitor = (__bridge_transfer KhaozGestureMonitor*)hook_;
    hook_ = nullptr;
    monitor->hook = nullptr;
    @try {
        [NSEvent removeMonitor:monitor->token];
        return true;
    } @catch (NSException*) {
        // The monitor block only holds a weak reference to the disarmed state.
        return false;
    }
}

} // namespace khaoz::platform
