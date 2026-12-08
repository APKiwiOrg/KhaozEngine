#include "cocoa_window_metrics.hpp"
#include "cocoa_frame_drawable.hpp"
#include "cocoa_host_call.hpp"

#import <AppKit/AppKit.h>

#include <algorithm>
#include <cmath>
#include <limits>

namespace {

uint32_t backing_pixels(double points, double scale) {
    const double pixels = points * scale;
    if (!(pixels > 0))
        return 0;
    return static_cast<uint32_t>(std::min(pixels, double{std::numeric_limits<uint32_t>::max()}));
}

} // namespace

@interface KhaozCocoaWindowObserver : NSObject
- (instancetype)initWithView:(NSView*)view
                   publisher:(khaoz::metal::cocoa_window_metrics*)publisher
                    activity:(khaoz::metal::device_activity*)activity;
- (void)sample:(NSNotification*)notification;
@end

@implementation KhaozCocoaWindowObserver {
    __weak NSView* _view;
    __weak NSWindow* _window;
    khaoz::metal::cocoa_window_metrics* _publisher;
    khaoz::metal::device_activity* _activity;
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
                [center addObserver:self selector:@selector(windowChanged:) name:name object:window];
            }
        }
        [self sample:nil];
    }
    return self;
}

- (void)dealloc {
    [[NSNotificationCenter defaultCenter] removeObserver:self];
}

- (void)windowChanged:(NSNotification*)notification {
    [self sample:notification];
}

- (void)sample:(NSNotification*)notification {
    khaoz::metal::require_cocoa_main_thread();
    const khaoz::metal::cocoa_host_call sampling(*_activity, khaoz::metal::cocoa_host_operation::sample_metrics);
    if (!sampling)
        return;
    const auto name = notification.name;
    const bool renew = [name isEqualToString:NSWindowDidDeminiaturizeNotification] ||
                       [name isEqualToString:NSWindowDidExposeNotification];
    auto* view = _view;
    auto* window = _window;
    const auto size = view.bounds.size;
    const double reported = window.backingScaleFactor;
    const double scale = std::isfinite(reported) && reported > 0 ? reported : 1;
    const auto width = backing_pixels(size.width, scale);
    const auto height = backing_pixels(size.height, scale);
    const bool available = window != nil && view.window == window && window.visible && !window.miniaturized &&
                           !view.hiddenOrHasHiddenAncestor && (window.occlusionState & NSWindowOcclusionStateVisible);
    _publisher->publish({width, height, available && width != 0 && height != 0, 0, scale}, renew);
}

@end

namespace khaoz::metal {

cocoa_window_metrics::cocoa_window_metrics(void* view, gpu::drawable_pixels initial, device_activity& activity)
    : pixels_(initial) {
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

gpu::drawable_pixels cocoa_window_metrics::snapshot() const {
    const std::lock_guard lock(mutex_);
    return pixels_;
}

void cocoa_window_metrics::refresh(const gpu::window_lease& lease) {
    @autoreleasepool {
        if (observer_ != nullptr) {
            [(__bridge KhaozCocoaWindowObserver*)observer_ sample:nil];
        } else {
            const auto pixels = lease.drawable();
            const std::lock_guard lock(mutex_);
            pixels_ = pixels;
        }
    }
}

void cocoa_window_metrics::publish(gpu::drawable_pixels next, bool renew) {
    const std::lock_guard lock(mutex_);
    const auto& previous = pixels_;
    if (!renew && next.width == previous.width && next.height == previous.height &&
        next.available == previous.available && next.backing_scale == previous.backing_scale)
        return;
    next.sequence = previous.sequence + 1;
    pixels_ = next;
}

} // namespace khaoz::metal
