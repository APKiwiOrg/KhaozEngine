#include "platform_gestures.hpp"

#include "platform_gestures_cocoa.hpp"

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

CocoaGestureInput read_event(NSWindow* window, NSEvent* event) {
    CocoaGestureInput input{};
    input.type = event.type;
    input.location = event.locationInWindow;
    input.content_height = NSHeight(window.contentView.bounds);
    input.modifiers = event.modifierFlags;
    input.phase = event.phase;
    if (input.type == NSEventTypeMagnify) {
        input.magnification = event.magnification;
    } else {
        input.precise = event.hasPreciseScrollingDeltas != NO;
        input.momentum = event.momentumPhase;
        input.dx = event.scrollingDeltaX;
        input.dy = event.scrollingDeltaY;
    }
    return input;
}

} // namespace

khaoz_platform_event normalize_cocoa_gesture(const CocoaGestureInput& input) {
    khaoz_platform_event sample{};
    sample.x = static_cast<float>(input.location.x);
    sample.y = static_cast<float>(input.content_height - input.location.y);
    if ((input.modifiers & NSEventModifierFlagControl) != 0)
        sample.modifiers |= KHAOZ_PLATFORM_MOD_CONTROL;
    if ((input.modifiers & NSEventModifierFlagCommand) != 0)
        sample.modifiers |= KHAOZ_PLATFORM_MOD_SUPER;
    if ((input.modifiers & NSEventModifierFlagShift) != 0)
        sample.modifiers |= KHAOZ_PLATFORM_MOD_SHIFT;
    if ((input.modifiers & NSEventModifierFlagOption) != 0)
        sample.modifiers |= KHAOZ_PLATFORM_MOD_ALT;

    if (input.type == NSEventTypeMagnify) {
        sample.code = KHAOZ_PLATFORM_GESTURE_MAGNIFY;
        sample.gesture_source = KHAOZ_PLATFORM_GESTURE_SOURCE_MACOS_NATIVE;
        sample.gesture_phase = phase(input.phase);
        sample.scale_factor = static_cast<float>(1.0 + input.magnification);
    } else {
        const bool command = (input.modifiers & (NSEventModifierFlagControl | NSEventModifierFlagCommand)) != 0;
        sample.code = input.precise ? KHAOZ_PLATFORM_GESTURE_PRECISE_SCROLL : KHAOZ_PLATFORM_GESTURE_WHEEL;
        sample.gesture_source = !input.precise && command ? KHAOZ_PLATFORM_GESTURE_SOURCE_MODIFIER_WHEEL_COMPATIBILITY
                                                          : KHAOZ_PLATFORM_GESTURE_SOURCE_MACOS_NATIVE;
        sample.gesture_phase = phase(input.momentum != NSEventPhaseNone ? input.momentum : input.phase);
        sample.momentum = input.momentum != NSEventPhaseNone ? 1u : 0u;
        sample.dx = static_cast<float>(input.dx);
        sample.dy = static_cast<float>(input.dy);
        sample.scale_factor = 1.0f;
    }
    return sample;
}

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
                                                        NSWindow* source = event.window;
                                                        if (state != nil && state->hook != nullptr && source != nil &&
                                                            source == weak_window) {
                                                            @try {
                                                                state->hook->post(
                                                                    normalize_cocoa_gesture(read_event(source, event)));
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
