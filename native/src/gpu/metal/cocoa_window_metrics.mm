#include "cocoa_window_metrics.hpp"
#include "cocoa_frame_drawable.hpp"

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
- (instancetype)initWithView:(NSView*)view publisher:(khaoz::metal::cocoa_window_metrics*)publisher;
- (void)sample:(BOOL)renew;
@end

@implementation KhaozCocoaWindowObserver {
    __weak NSView* _view;
    __weak NSWindow* _window;
    khaoz::metal::cocoa_window_metrics* _publisher;
}

- (instancetype)initWithView:(NSView*)view publisher:(khaoz::metal::cocoa_window_metrics*)publisher {
    self = [super init];
    if (self) {
        _view = view;
        _window = view.window;
        _publisher = publisher;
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
        [self sample:NO];
    }
    return self;
}

- (void)dealloc {
    [[NSNotificationCenter defaultCenter] removeObserver:self];
}

- (void)windowChanged:(NSNotification*)notification {
    [self sample:([notification.name isEqualToString:NSWindowDidDeminiaturizeNotification] ||
                  [notification.name isEqualToString:NSWindowDidExposeNotification])];
}

- (void)sample:(BOOL)renew {
    khaoz::metal::require_cocoa_main_thread();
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

cocoa_window_metrics::cocoa_window_metrics(void* view, gpu::drawable_pixels initial) : pixels_(initial) {
    if (view != nullptr) {
        @autoreleasepool {
            auto* observer = [[KhaozCocoaWindowObserver alloc] initWithView:(__bridge NSView*)view publisher:this];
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
            [(__bridge KhaozCocoaWindowObserver*)observer_ sample:NO];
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
