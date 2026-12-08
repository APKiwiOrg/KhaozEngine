#include "cocoa_window_metrics.hpp"
#include "cocoa_frame_drawable.hpp"
#include "cocoa_host_call.hpp"

#import <AppKit/AppKit.h>

#include <algorithm>
#include <cmath>
#include <cstdint>
#include <limits>

namespace {

enum class sample_trigger : std::uint8_t { refresh, change, renewal };

constexpr int max_metrics_passes = 3;

uint32_t backing_pixels(double points, double scale) {
    const double pixels = points * scale;
    if (!(pixels > 0))
        return 0;
    return static_cast<uint32_t>(std::min(pixels, double{std::numeric_limits<uint32_t>::max()}));
}

khaoz::gpu::drawable_pixels read_metrics(NSView* view, NSWindow* window) {
    const auto size = view.bounds.size;
    const double reported = window.backingScaleFactor;
    const double scale = std::isfinite(reported) && reported > 0 ? reported : 1;
    const auto width = backing_pixels(size.width, scale);
    const auto height = backing_pixels(size.height, scale);
    const bool available = window != nil && view.window == window && window.visible && !window.miniaturized &&
                           !view.hiddenOrHasHiddenAncestor && (window.occlusionState & NSWindowOcclusionStateVisible);
    return {width, height, available && width != 0 && height != 0, 0, scale};
}

} // namespace

@interface KhaozCocoaWindowObserver : NSObject
- (instancetype)initWithView:(NSView*)view
                   publisher:(khaoz::metal::cocoa_window_metrics*)publisher
                    activity:(khaoz::metal::device_activity*)activity;
- (void)sample:(sample_trigger)trigger;
@end

@implementation KhaozCocoaWindowObserver {
    __weak NSView* _view;
    __weak NSWindow* _window;
    khaoz::metal::cocoa_window_metrics* _publisher;
    khaoz::metal::device_activity* _activity;
    bool _sampling;
}

- (instancetype)initWithView:(NSView*)view
                   publisher:(khaoz::metal::cocoa_window_metrics*)publisher
                    activity:(khaoz::metal::device_activity*)activity {
    self = [super init];
    if (self) {
        _view = view;
        _window = view.window;
        _publisher = publisher;
        _activity = activity;
        auto* window = _window;
        if (window != nil) {
            auto* center = [NSNotificationCenter defaultCenter];
            for (NSNotificationName name in @[
                     NSWindowDidResizeNotification, NSWindowDidChangeBackingPropertiesNotification,
                     NSWindowDidChangeOcclusionStateNotification, NSWindowDidMiniaturizeNotification,
                     NSWindowDidDeminiaturizeNotification, NSWindowDidExposeNotification
                 ]) {
                const bool renew = [name isEqualToString:NSWindowDidDeminiaturizeNotification] ||
                                   [name isEqualToString:NSWindowDidExposeNotification];
                [center addObserver:self
                           selector:renew ? @selector(windowRenewed:) : @selector(windowChanged:)
                               name:name
                             object:window];
            }
        }
        [self sample:sample_trigger::refresh];
    }
    return self;
}

- (void)dealloc {
    [[NSNotificationCenter defaultCenter] removeObserver:self];
}

- (void)windowChanged:(NSNotification*)notification {
    [self sample:sample_trigger::change];
}

- (void)windowRenewed:(NSNotification*)notification {
    [self sample:sample_trigger::renewal];
}

- (void)sample:(sample_trigger)trigger {
    khaoz::metal::require_cocoa_main_thread();
    if (_sampling) {
        if (trigger != sample_trigger::refresh)
            _publisher->invalidate(true);
        return;
    }
    const khaoz::metal::cocoa_host_call sampling(*_activity, khaoz::metal::cocoa_host_operation::sample_metrics);
    if (!sampling)
        return;
    if (trigger != sample_trigger::refresh)
        _publisher->invalidate(trigger == sample_trigger::renewal);
    _sampling = true;
    @try {
        for (int pass = 0; pass < max_metrics_passes; ++pass) {
            const auto epoch = _publisher->snapshot().epoch;
            const bool polled = pass == 0 && trigger == sample_trigger::refresh;
            if (_publisher->publish_if_current(epoch, read_metrics(_view, _window), polled))
                break;
        }
    } @finally {
        _sampling = false;
    }
}

@end

namespace khaoz::metal {

cocoa_window_metrics::cocoa_window_metrics(void* view, gpu::drawable_pixels initial, device_activity& activity)
    : snapshot_{initial, initial.sequence} {
    if (view != nullptr) {
        @autoreleasepool {
            auto* observer = [[KhaozCocoaWindowObserver alloc] initWithView:(__bridge NSView*)view
                                                                  publisher:this
                                                                   activity:&activity];
            observer_ = (__bridge_retained void*)observer;
        }
    }
}

cocoa_window_metrics::~cocoa_window_metrics() {
    @autoreleasepool {
        static_cast<void>((__bridge_transfer KhaozCocoaWindowObserver*)observer_);
    }
}

cocoa_metrics_snapshot cocoa_window_metrics::snapshot() const {
    const std::lock_guard lock(mutex_);
    return snapshot_;
}

void cocoa_window_metrics::refresh(const gpu::window_lease& lease) {
    @autoreleasepool {
        if (observer_ != nullptr) {
            [(__bridge KhaozCocoaWindowObserver*)observer_ sample:sample_trigger::refresh];
        } else {
            const auto pixels = lease.drawable();
            const std::lock_guard lock(mutex_);
            snapshot_ = {pixels, pixels.sequence};
        }
    }
}

void cocoa_window_metrics::invalidate(bool renew) {
    const std::lock_guard lock(mutex_);
    ++snapshot_.epoch;
    snapshot_.dirty = true;
    if (renew)
        snapshot_.pixels.sequence = snapshot_.epoch;
}

bool cocoa_window_metrics::publish_if_current(uint64_t epoch, gpu::drawable_pixels next, bool polled) {
    const std::lock_guard lock(mutex_);
    if (epoch != snapshot_.epoch)
        return false;
    const auto& previous = snapshot_.pixels;
    next.sequence = previous.sequence;
    if (next.width != previous.width || next.height != previous.height || next.available != previous.available ||
        next.backing_scale != previous.backing_scale) {
        if (polled)
            ++snapshot_.epoch;
        next.sequence = snapshot_.epoch;
    }
    snapshot_.pixels = next;
    snapshot_.dirty = false;
    return true;
}

} // namespace khaoz::metal
