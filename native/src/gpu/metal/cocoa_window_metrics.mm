#include "cocoa_window_metrics.hpp"
#include "cocoa_frame_drawable.hpp"
#include "cocoa_host_call.hpp"

#import <AppKit/AppKit.h>

#include <algorithm>
#include <cmath>
#include <limits>

namespace {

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

class metrics_sample {
  public:
    explicit metrics_sample(metrics_sample*& active) noexcept : active_(active) { active_ = this; }
    ~metrics_sample() { active_ = nullptr; }
    metrics_sample(const metrics_sample&) = delete;
    metrics_sample& operator=(const metrics_sample&) = delete;

    void renew_on_restore_or_expose(NSNotification* notification) {
        const auto name = notification.name;
        if ([name isEqualToString:NSWindowDidDeminiaturizeNotification] ||
            [name isEqualToString:NSWindowDidExposeNotification])
            renew_ = true;
    }

    void invalidate() noexcept {
        stale_ = true;
        renew_ = true;
    }

    void begin_pass() noexcept { stale_ = false; }
    bool stale() const noexcept { return stale_; }
    bool renews_sequence() const noexcept { return renew_; }

  private:
    metrics_sample*& active_;
    bool stale_{};
    bool renew_{};
};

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
    metrics_sample* _activeSample;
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
    if (_activeSample != nullptr) {
        _activeSample->invalidate();
        return;
    }
    const khaoz::metal::cocoa_host_call sampling(*_activity, khaoz::metal::cocoa_host_operation::sample_metrics);
    if (!sampling)
        return;
    metrics_sample sample(_activeSample);
    sample.renew_on_restore_or_expose(notification);
    khaoz::gpu::drawable_pixels next{};
    for (int pass = 0; pass < max_metrics_passes; ++pass) {
        sample.begin_pass();
        next = read_metrics(_view, _window);
        if (!sample.stale())
            break;
    }
    _publisher->publish(next, sample.renews_sequence(), sample.stale());
}

@end

namespace khaoz::metal {

cocoa_window_metrics::cocoa_window_metrics(void* view, gpu::drawable_pixels initial, device_activity& activity)
    : snapshot_{initial} {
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
    auto snapshot = snapshot_;
    snapshot.pixels.available = snapshot.pixels.available && !snapshot.dirty;
    return snapshot;
}

void cocoa_window_metrics::refresh(const gpu::window_lease& lease) {
    @autoreleasepool {
        if (observer_ != nullptr) {
            [(__bridge KhaozCocoaWindowObserver*)observer_ sample:nil];
        } else {
            const auto pixels = lease.drawable();
            const std::lock_guard lock(mutex_);
            snapshot_ = {pixels};
        }
    }
}

void cocoa_window_metrics::publish(gpu::drawable_pixels next, bool renew, bool dirty) {
    const std::lock_guard lock(mutex_);
    const auto& previous = snapshot_.pixels;
    if (!renew && dirty == snapshot_.dirty && next.width == previous.width && next.height == previous.height &&
        next.available == previous.available && next.backing_scale == previous.backing_scale)
        return;
    next.sequence = previous.sequence + 1;
    snapshot_ = {next, dirty};
}

} // namespace khaoz::metal
