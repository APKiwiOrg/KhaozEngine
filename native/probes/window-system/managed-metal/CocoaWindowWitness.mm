#include "CocoaLayerTrace.hpp"

#import <AppKit/AppKit.h>
#import <CoreGraphics/CoreGraphics.h>
#import <Metal/Metal.h>
#import <QuartzCore/CAMetalLayer.h>
#import <QuartzCore/CABase.h>
#import <objc/runtime.h>

#include <atomic>
#include <cstdint>
#include <memory>
#include <mutex>

struct window_state {
    double point_width, point_height, scale, layer_width, layer_height;
    uint32_t view_live, layer_attached, visible, close_started;
};

struct presentation_state {
    uint64_t occlusion_state;
    double sampled_at;
    uint32_t sampled, occlusion_visible, has_screen, display_id, app_active, key_window, window_visible;
};

struct presentation_cache {
    std::mutex mutex;
    presentation_state latest{};
};

struct layer_configuration {
    uint64_t maximum_drawable_count, pixel_format;
    double refresh_rate_hz;
    uint32_t display_id, display_sync_enabled, framebuffer_only, presents_with_transaction, opaque;
};

struct drawable_state {
    uint64_t serial, drawable, reported_drawable, width, height;
    double presented_time;
    uint32_t called, held, completed, drain_released, alive;
    presentation_state at_acquire, at_present, at_handler;
    double handler_observed_at;
    uint32_t handler_on_main_thread;
};

struct control_drain {
    window_state before, after;
    uint64_t serial, drawable;
    uint32_t outstanding, queue_completed;
    drawable_state at_drain_end;
};

@interface SmokeDrawable : NSObject {
  @public
    __weak id<CAMetalDrawable> drawable;
    id<MTLSharedEvent> hold;
    id<MTLCommandQueue> queue;
    drawable_state state;
    control_drain drain;
    std::atomic<bool> called, completed;
}
@end

@implementation SmokeDrawable
@end

@interface SmokeWindow : NSObject {
  @public
    NSWindow* host;
    NSView* view;
    CAMetalLayer* layer;
    id close_observer;
    NSArray* presentation_observers;
    Class command_buffer_class;
    std::shared_ptr<presentation_cache> presentation;
    SmokeDrawable* latest;
    uint64_t serial;
    bool release_on_wait;
    bool close_started;
}
@end

@implementation SmokeWindow
@end

namespace {
SmokeWindow* watched;
Method next_method, present_method, wait_method;
id<CAMetalDrawable> (*original_next)(CAMetalLayer*, SEL);
void (*original_present)(id<MTLCommandBuffer>, SEL, id<MTLDrawable>);
void (*original_wait)(id<MTLCommandBuffer>, SEL);

window_state read_window(SmokeWindow* watch) {
    const auto points = watch->view.bounds.size;
    const auto pixels = watch->layer.drawableSize;
    return {points.width, points.height, watch->host.backingScaleFactor, pixels.width, pixels.height,
            watch->view.window == watch->host && watch->host.contentView == watch->view,
            watch->view.layer == watch->layer, watch->host.visible, watch->close_started};
}

uint32_t display_id(NSScreen* screen) {
    NSNumber* number = screen.deviceDescription[@"NSScreenNumber"];
    return number.unsignedIntValue;
}

presentation_state sample_presentation(SmokeWindow* watch) {
    NSWindow* host = watch->host;
    const auto occlusion = host.occlusionState;
    NSScreen* screen = host.screen;
    const presentation_state sample{occlusion, CACurrentMediaTime(), 1,
        (occlusion & NSWindowOcclusionStateVisible) != 0, screen != nil, display_id(screen),
        NSApp.active, host.keyWindow, host.visible};
    const std::lock_guard lock(watch->presentation->mutex);
    watch->presentation->latest = sample;
    return sample;
}

presentation_state latest_presentation(presentation_cache& cache) {
    const std::lock_guard lock(cache.mutex);
    return cache.latest;
}

NSArray* observe_presentation_state(SmokeWindow* watch) {
    __weak SmokeWindow* weak_watch = watch;
    void (^sample)(NSNotification*) = ^(NSNotification*) {
        SmokeWindow* current = weak_watch;
        if (current != nil && [NSThread isMainThread])
            sample_presentation(current);
    };
    NSNotificationCenter* center = NSNotificationCenter.defaultCenter;
    NSMutableArray* observers = [NSMutableArray array];
    for (NSNotificationName name in @[NSWindowDidChangeOcclusionStateNotification, NSWindowDidChangeScreenNotification,
                                      NSWindowDidBecomeKeyNotification, NSWindowDidResignKeyNotification])
        [observers addObject:[center addObserverForName:name object:watch->host queue:nil usingBlock:sample]];
    for (NSNotificationName name in @[NSApplicationDidBecomeActiveNotification, NSApplicationDidResignActiveNotification])
        [observers addObject:[center addObserverForName:name object:NSApp queue:nil usingBlock:sample]];
    return observers;
}

drawable_state read_drawable(SmokeDrawable* frame) {
    if (frame == nil)
        return {};
    drawable_state out{};
    out.serial = frame->state.serial;
    out.drawable = frame->state.drawable;
    out.width = frame->state.width;
    out.height = frame->state.height;
    out.held = frame->state.held;
    out.drain_released = frame->state.drain_released;
    out.completed = frame->completed.load(std::memory_order_acquire);
    out.alive = frame->drawable != nil;
    out.at_acquire = frame->state.at_acquire;
    out.at_present = frame->state.at_present;
    if (frame->called.load(std::memory_order_acquire)) {
        out.called = 1;
        out.reported_drawable = frame->state.reported_drawable;
        out.presented_time = frame->state.presented_time;
        out.at_handler = frame->state.at_handler;
        out.handler_observed_at = frame->state.handler_observed_at;
        out.handler_on_main_thread = frame->state.handler_on_main_thread;
    }
    return out;
}

id<CAMetalDrawable> observe_next(CAMetalLayer* layer, SEL selector) {
    if (![NSThread isMainThread] || watched == nil || layer != watched->layer)
        return original_next(layer, selector);
    layer_trace::will_acquire(layer);
    id<CAMetalDrawable> actual = original_next(layer, selector);
    layer_trace::acquired(actual);
    if (actual == nil)
        return actual;

    SmokeDrawable* frame = [SmokeDrawable new];
    frame->drawable = actual;
    frame->state.serial = ++watched->serial;
    frame->state.drawable = actual.drawableID;
    frame->state.width = actual.texture.width;
    frame->state.height = actual.texture.height;
    frame->state.at_acquire = sample_presentation(watched);
    __weak SmokeWindow* owner = watched;
    const auto cache = watched->presentation;
    [actual addPresentedHandler:^(id<MTLDrawable> presented) {
        SmokeWindow* window = [NSThread isMainThread] ? owner : nil;
        // A Metal callback away from the owner can only use a timestamped AppKit sample.
        frame->state.at_handler = window != nil ? sample_presentation(window) : latest_presentation(*cache);
        frame->state.handler_observed_at = CACurrentMediaTime();
        frame->state.handler_on_main_thread = [NSThread isMainThread];
        frame->state.reported_drawable = presented.drawableID;
        frame->state.presented_time = presented.presentedTime;
        frame->called.store(true, std::memory_order_release);
    }];
    watched->latest = frame;
    return actual;
}

void observe_present(id<MTLCommandBuffer> buffer, SEL selector, id<MTLDrawable> actual) {
    SmokeDrawable* frame = ![NSThread isMainThread] || watched == nil ? nil : watched->latest;
    if (frame == nil || actual != frame->drawable) {
        if ([NSThread isMainThread])
            layer_trace::present(actual);
        original_present(buffer, selector, actual);
        return;
    }
    if (frame->hold != nil) {
        frame->queue = buffer.commandQueue;
        [buffer encodeWaitForEvent:frame->hold value:1];
        frame->state.held = 1;
        [buffer addCompletedHandler:^(id<MTLCommandBuffer> finished) {
            frame->completed.store(finished.status == MTLCommandBufferStatusCompleted, std::memory_order_release);
        }];
    }
    frame->state.at_present = sample_presentation(watched);
    layer_trace::present(actual);
    original_present(buffer, selector, actual);
}

void observe_wait(id<MTLCommandBuffer> buffer, SEL selector) {
    SmokeDrawable* frame = ![NSThread isMainThread] || watched == nil ? nil : watched->latest;
    if (frame == nil || !watched->release_on_wait || !frame->state.held || frame->state.drain_released ||
        buffer.commandQueue != frame->queue) {
        original_wait(buffer, selector);
        return;
    }

    SmokeWindow* window = watched;
    frame->drain.before = read_window(window);
    frame->drain.serial = frame->state.serial;
    frame->drain.drawable = frame->state.drawable;
    frame->drain.outstanding = frame->hold.signaledValue == 0 &&
        !frame->completed.load(std::memory_order_acquire) && !frame->called.load(std::memory_order_acquire);
    frame->state.drain_released = 1;
    frame->hold.signaledValue = 1;
    original_wait(buffer, selector);
    // Sample retirement before confirming the host is still attached.
    frame->drain.at_drain_end = read_drawable(frame);
    frame->drain.after = read_window(window);
    frame->drain.queue_completed = buffer.status == MTLCommandBufferStatusCompleted;
}

void restore_hooks() {
    if (wait_method != nullptr)
        method_setImplementation(wait_method, reinterpret_cast<IMP>(original_wait));
    if (present_method != nullptr)
        method_setImplementation(present_method, reinterpret_cast<IMP>(original_present));
    method_setImplementation(next_method, reinterpret_cast<IMP>(original_next));
    next_method = present_method = wait_method = nullptr;
}

void observe_present_calls(SmokeWindow* watch) {
    id<MTLCommandBuffer> sample = [[watch->layer.device newCommandQueue] commandBuffer];
    watch->command_buffer_class = object_getClass(sample);
    present_method = class_getInstanceMethod(watch->command_buffer_class, @selector(presentDrawable:));
    if (present_method == nullptr)
        return;
    original_present = reinterpret_cast<decltype(original_present)>(method_getImplementation(present_method));
    method_setImplementation(present_method, reinterpret_cast<IMP>(observe_present));
}
}

extern "C" {

void* smoke_watch_window(void* handle) {
    @autoreleasepool {
        NSWindow* host = (__bridge NSWindow*)handle;
        NSView* view = host.contentView;
        if (![NSThread isMainThread] || watched != nil || ![view.layer isKindOfClass:[CAMetalLayer class]])
            return nullptr;
        auto* layer = (CAMetalLayer*)view.layer;
        next_method = class_getInstanceMethod(object_getClass(layer), @selector(nextDrawable));
        if (next_method == nullptr)
            return nullptr;
        watched = [SmokeWindow new];
        watched->host = host;
        watched->view = view;
        watched->layer = layer;
        layer_trace::watch(layer);
        watched->presentation = std::make_shared<presentation_cache>();
        __weak SmokeWindow* closing = watched;
        watched->close_observer =
            [NSNotificationCenter.defaultCenter addObserverForName:NSWindowWillCloseNotification
                                                           object:host
                                                            queue:nil
                                                       usingBlock:^(NSNotification*) {
                SmokeWindow* window = closing;
                if (window != nil && [NSThread isMainThread]) {
                    window->close_started = true;
                    sample_presentation(window);
                }
            }];
        watched->presentation_observers = observe_presentation_state(watched);
        sample_presentation(watched);
        observe_present_calls(watched);
        // Keep the stock attachment and forward the real drawable through the same Metal API.
        original_next = reinterpret_cast<decltype(original_next)>(method_getImplementation(next_method));
        method_setImplementation(next_method, reinterpret_cast<IMP>(observe_next));
        return (__bridge_retained void*)watched;
    }
}

void smoke_unwatch_window(void* handle) {
    @autoreleasepool {
        SmokeWindow* watch = (__bridge_transfer SmokeWindow*)handle;
        if (watch->latest != nil)
            watch->latest->hold.signaledValue = 1;
        for (id observer in watch->presentation_observers)
            [NSNotificationCenter.defaultCenter removeObserver:observer];
        [NSNotificationCenter.defaultCenter removeObserver:watch->close_observer];
        restore_hooks();
        watched = nil;
    }
}

void smoke_read_window(void* handle, window_state* out) {
    *out = read_window((__bridge SmokeWindow*)handle);
}

void smoke_read_window_presentation(void* handle, presentation_state* out) {
    @autoreleasepool {
        *out = sample_presentation((__bridge SmokeWindow*)handle);
    }
}

void smoke_read_layer_configuration(void* handle, layer_configuration* out) {
    @autoreleasepool {
        auto* watch = (__bridge SmokeWindow*)handle;
        CAMetalLayer* layer = watch->layer;
        const auto display = display_id(watch->host.screen);
        double refresh_rate = 0;
        if (display != kCGNullDirectDisplay) {
            CGDisplayModeRef mode = CGDisplayCopyDisplayMode(display);
            if (mode != nullptr) {
                refresh_rate = CGDisplayModeGetRefreshRate(mode);
                CFRelease(mode);
            }
        }
        *out = {layer.maximumDrawableCount, layer.pixelFormat, refresh_rate, display,
                layer.displaySyncEnabled, layer.framebufferOnly, layer.presentsWithTransaction, layer.opaque};
    }
}

void smoke_read_control_drain(void* handle, control_drain* out) {
    SmokeDrawable* frame = ((__bridge SmokeWindow*)handle)->latest;
    *out = frame == nil ? control_drain{} : frame->drain;
}

const char* smoke_device_class(void* handle) {
    return object_getClassName(((__bridge SmokeWindow*)handle)->layer.device);
}

uint64_t smoke_device_id(void* handle) {
    return ((__bridge SmokeWindow*)handle)->layer.device.registryID;
}

void smoke_clear_drawable(void* handle) {
    ((__bridge SmokeWindow*)handle)->latest = nil;
}

void smoke_read_drawable(void* handle, drawable_state* out) {
    *out = read_drawable(((__bridge SmokeWindow*)handle)->latest);
}

bool smoke_hold_drawable(void* handle, bool release_on_wait) {
    @autoreleasepool {
        auto* watch = (__bridge SmokeWindow*)handle;
        SmokeDrawable* frame = watch->latest;
        if (frame == nil || frame->drawable == nil || present_method == nullptr || frame->hold != nil)
            return false;
        frame->hold = [watch->layer.device newSharedEvent];
        if (frame->hold == nil)
            return false;
        Method wait = release_on_wait ? class_getInstanceMethod(watch->command_buffer_class, @selector(waitUntilCompleted)) : nullptr;
        if (release_on_wait && wait == nullptr)
            return false;
        watch->release_on_wait = release_on_wait;
        if (wait != nullptr) {
            wait_method = wait;
            original_wait = reinterpret_cast<decltype(original_wait)>(method_getImplementation(wait_method));
            method_setImplementation(wait_method, reinterpret_cast<IMP>(observe_wait));
        }
        return true;
    }
}

void smoke_release_drawable(void* handle) {
    SmokeDrawable* frame = ((__bridge SmokeWindow*)handle)->latest;
    if (frame != nil)
        frame->hold.signaledValue = 1;
}

void smoke_pump() {
    @autoreleasepool {
        CFRunLoopRunInMode(kCFRunLoopDefaultMode, 0.01, false);
        [NSApp updateWindows];
        if (watched != nil)
            sample_presentation(watched);
    }
}

bool smoke_move_to_scale(void* handle, bool retina) {
    @autoreleasepool {
        NSWindow* host = ((__bridge SmokeWindow*)handle)->host;
        for (NSScreen* screen in NSScreen.screens) {
            if (retina ? screen.backingScaleFactor <= 1 : screen.backingScaleFactor == host.backingScaleFactor)
                continue;
            NSRect bounds = screen.visibleFrame;
            NSRect current = host.frame;
            [host setFrameOrigin:NSMakePoint(NSMidX(bounds) - current.size.width / 2,
                                            NSMidY(bounds) - current.size.height / 2)];
            return true;
        }
        return false;
    }
}

} // extern "C"
