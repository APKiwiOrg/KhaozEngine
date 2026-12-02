#pragma once

#include "khaoz/khaoz_platform.h"

#import <AppKit/AppKit.h>

namespace khaoz::platform {

struct CocoaGestureInput {
    NSEventType type{NSEventTypeScrollWheel};
    NSPoint location{};
    CGFloat content_height{};
    NSEventModifierFlags modifiers{};
    NSEventPhase phase{};
    NSEventPhase momentum{};
    CGFloat dx{};
    CGFloat dy{};
    CGFloat magnification{};
    bool precise{};
};

khaoz_platform_event normalize_cocoa_gesture(const CocoaGestureInput& input);

} // namespace khaoz::platform
