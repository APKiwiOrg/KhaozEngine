#import <AppKit/AppKit.h>
#import <Metal/Metal.h>
#import <QuartzCore/CAMetalLayer.h>
#import <objc/runtime.h>

#include <atomic>
#include <cstdint>

struct window_state {
    double point_width, point_height, scale, layer_width, layer_height;
    uint32_t view_live, layer_attached, visible, close_started;
};

struct drawable_state {
    uint64_t serial, drawable, reported_drawable, width, height;
    double presented_time;
    uint32_t called, held, completed, drain_released, alive;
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
    if (frame->called.load(std::memory_order_acquire)) {
        out.called = 1;
        out.reported_drawable = frame->state.reported_drawable;
        out.presented_time = frame->state.presented_time;
    }
    return out;
}

id<CAMetalDrawable> observe_next(CAMetalLayer* layer, SEL selector) {
    id<CAMetalDrawable> actual = original_next(layer, selector);
    if (![NSThread isMainThread] || watched == nil || layer != watched->layer || actual == nil)
        return actual;

    SmokeDrawable* frame = [SmokeDrawable new];
    frame->drawable = actual;
    frame->state.serial = ++watched->serial;
    frame->state.drawable = actual.drawableID;
    frame->state.width = actual.texture.width;
    frame->state.height = actual.texture.height;
    [actual addPresentedHandler:^(id<MTLDrawable> presented) {
        frame->state.reported_drawable = presented.drawableID;
        frame->state.presented_time = presented.presentedTime;
        frame->called.store(true, std::memory_order_release);
    }];
    watched->latest = frame;
    return actual;
}

void observe_present(id<MTLCommandBuffer> buffer, SEL selector, id<MTLDrawable> actual) {
    SmokeDrawable* frame = ![NSThread isMainThread] || watched == nil ? nil : watched->latest;
    if (frame != nil && frame->hold != nil && actual == frame->drawable) {
        frame->queue = buffer.commandQueue;
        [buffer encodeWaitForEvent:frame->hold value:1];
        frame->state.held = 1;
        [buffer addCompletedHandler:^(id<MTLCommandBuffer> finished) {
            frame->completed.store(finished.status == MTLCommandBufferStatusCompleted, std::memory_order_release);
        }];
    }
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
        __weak SmokeWindow* closing = watched;
        watched->close_observer =
            [NSNotificationCenter.defaultCenter addObserverForName:NSWindowWillCloseNotification
                                                           object:host
                                                            queue:nil
                                                       usingBlock:^(NSNotification*) {
                SmokeWindow* window = closing;
                if (window != nil)
                    window->close_started = true;
            }];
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
        [NSNotificationCenter.defaultCenter removeObserver:watch->close_observer];
        restore_hooks();
        watched = nil;
    }
}

void smoke_read_window(void* handle, window_state* out) {
    *out = read_window((__bridge SmokeWindow*)handle);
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
        if (frame == nil || frame->drawable == nil || present_method != nullptr)
            return false;
        id<MTLDevice> device = watch->layer.device;
        frame->hold = [device newSharedEvent];
        id<MTLCommandBuffer> sample = [[device newCommandQueue] commandBuffer];
        if (frame->hold == nil || sample == nil)
            return false;
        Class type = object_getClass(sample);
        Method present = class_getInstanceMethod(type, @selector(presentDrawable:));
        Method wait = release_on_wait ? class_getInstanceMethod(type, @selector(waitUntilCompleted)) : nullptr;
        if (present == nullptr || (release_on_wait && wait == nullptr))
            return false;
        watch->release_on_wait = release_on_wait;
        present_method = present;
        original_present = reinterpret_cast<decltype(original_present)>(method_getImplementation(present_method));
        method_setImplementation(present_method, reinterpret_cast<IMP>(observe_present));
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
