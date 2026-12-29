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

bool same_metrics(const khaoz::gpu::drawable_pixels& left, const khaoz::gpu::drawable_pixels& right) {
    return left.width == right.width && left.height == right.height && left.available == right.available &&
           left.backing_scale == right.backing_scale;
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
                     NSWindowDidDeminiaturizeNotification, NSWindowDidExposeNotification,
                     NSWindowDidChangeScreenNotification
                 ]) {
                const bool renew = [name isEqualToString:NSWindowDidDeminiaturizeNotification] ||
                                   [name isEqualToString:NSWindowDidExposeNotification];
                [center addObserver:self
                           selector:renew ? @selector(windowRenewed:) : @selector(windowChanged:)
                               name:name
                             object:window];
            }
            [center addObserver:self
                       selector:@selector(windowWillEnterFullScreen:)
                           name:NSWindowWillEnterFullScreenNotification
                         object:window];
            // AppKit posts the failure notification without declaring its name in the SDK.
            for (NSNotificationName name in @[
                     NSWindowDidEnterFullScreenNotification, NSWindowWillExitFullScreenNotification,
                     NSWindowDidExitFullScreenNotification, @"NSWindowDidFailToEnterFullScreenNotification"
                 ]) {
                [center addObserver:self selector:@selector(fullScreenEntryEnded:) name:name object:window];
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

- (void)windowWillEnterFullScreen:(NSNotification*)notification {
    _publisher->begin_fullscreen_entry();
    [self sample:sample_trigger::refresh];
}

- (void)fullScreenEntryEnded:(NSNotification*)notification {
    if (_publisher->finish_fullscreen_entry())
        [self sample:sample_trigger::refresh];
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
            const auto epoch = _publisher->sample_epoch();
            if (_publisher->publish_if_current(epoch, read_metrics(_view, _window)))
                break;
        }
    } @finally {
        _sampling = false;
    }
}

@end

namespace khaoz::metal {

cocoa_window_metrics::cocoa_window_metrics(void* view, gpu::drawable_pixels initial, device_activity& activity,
                                           cocoa_metrics_clock clock)
    : pixels_(initial), epoch_(initial.sequence), fullscreen_entry_(clock) {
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
    return {pixels_, epoch_, dirty_ || fullscreen_entry_.expired()};
}

void cocoa_window_metrics::refresh(const gpu::window_lease& lease) {
    @autoreleasepool {
        if (observer_ != nullptr) {
            [(__bridge KhaozCocoaWindowObserver*)observer_ sample:sample_trigger::refresh];
        } else {
            const auto pixels = lease.drawable();
            const std::lock_guard lock(mutex_);
            pixels_ = pixels;
            epoch_ = pixels.sequence;
        }
    }
}

void cocoa_window_metrics::invalidate(bool renew) {
    const std::lock_guard lock(mutex_);
    invalidate_locked(renew);
}

void cocoa_window_metrics::invalidate_locked(bool renew) noexcept {
    ++epoch_;
    dirty_ = true;
    if (renew)
        pixels_.sequence = epoch_;
}

void cocoa_window_metrics::begin_fullscreen_entry() {
    const std::lock_guard lock(mutex_);
    fullscreen_entry_.begin();
    invalidate_locked(false);
}

bool cocoa_window_metrics::finish_fullscreen_entry() {
    const std::lock_guard lock(mutex_);
    if (!fullscreen_entry_.finish())
        return false;
    invalidate_locked(true);
    return true;
}

uint64_t cocoa_window_metrics::sample_epoch() {
    const std::lock_guard lock(mutex_);
    if (fullscreen_entry_.expired()) {
        fullscreen_entry_.finish();
        invalidate_locked(true);
    }
    return epoch_;
}

bool cocoa_window_metrics::publish_if_current(uint64_t epoch, gpu::drawable_pixels next) {
    const std::lock_guard lock(mutex_);
    if (epoch != epoch_)
        return false;
    next.available = next.available && !fullscreen_entry_.active();
    next.sequence = same_metrics(next, pixels_) ? pixels_.sequence : ++epoch_;
    pixels_ = next;
    dirty_ = false;
    return true;
}

} // namespace khaoz::metal
