// Watches every CAMetalLayer of the process and reads and drives the probe's own NSWindow.
#import <AppKit/AppKit.h>
#import <CoreGraphics/CoreGraphics.h>
#import <Metal/Metal.h>
#import <QuartzCore/QuartzCore.h>
#import <objc/runtime.h>
#include <atomic>
#include <mutex>
#include <string>

struct night_counts {
    uint32_t acquired, refused, presented, dropped, outstanding_at_close, after_close;
    double longest_after_close_ms, longest_acquire_ms;
};
struct night_window {
    double x, y, width, height, scale, layer_width, layer_height, screen_width, screen_height, notch, menu_and_dock;
    uint32_t visible, key, active, miniaturized, fullscreen, on_space, occluded, titled, sync, window_id;
    int32_t level, mode_width, mode_height, mode_pixels, mode_hz;
};

namespace {
std::atomic<uint32_t> acquired, refused, presented, dropped, after_close, at_close;
bool handlers = true;
std::atomic<double> close_began{0}, longest_after{0}, longest_acquire{0};
std::mutex guard;
std::string phase = "open", refusals, slow;
id<MTLSharedEvent> hold;
double hold_after_close_ms = 0;
void (*original_present)(id<MTLCommandBuffer>, SEL, id<MTLDrawable>);
id<CAMetalDrawable> (*original)(CAMetalLayer*, SEL);

// The entry as AppKit reports it. With `stuck`, the first request in it answers as on a real display: one second, then none.
bool entering, stuck, answered;
double entry_began, entry_took;
uint32_t entry_requests;

id<CAMetalDrawable> next(CAMetalLayer* layer, SEL selector) {
    const double begun = CACurrentMediaTime();
    if (entering) ++entry_requests;
    const bool keep = entering && stuck && !answered;
    if (keep) { answered = true; [NSThread sleepForTimeInterval:1]; }
    id<CAMetalDrawable> drawable = keep ? nil : original(layer, selector);
    const double ms = (CACurrentMediaTime() - begun) * 1000;
    if (ms > longest_acquire) longest_acquire = ms;
    if (ms > 100) {
        const std::lock_guard lock(guard);
        slow += phase + "@" + std::to_string(int(ms)) + "ms ";
    }
    if (drawable == nil) {
        ++refused;
        const std::lock_guard lock(guard);
        refusals += phase + "@" + std::to_string(int(ms)) + "ms ";
        return nil;
    }
    ++acquired;
    if (!handlers) return drawable;
    [drawable addPresentedHandler:^(id<MTLDrawable> shown) {
        ++presented;
        if (shown.presentedTime <= 0) ++dropped;
        const double began = close_began;
        if (began > 0) {
            ++after_close;
            const double late = (CACurrentMediaTime() - began) * 1000;
            if (late > longest_after) longest_after = late;
        }
    }];
    return drawable;
}
// Keeps the GPU busy with this frame until the event is signalled, as a frame does that takes long.
void present(id<MTLCommandBuffer> buffer, SEL selector, id<MTLDrawable> drawable) {
    if (hold != nil) [buffer encodeWaitForEvent:hold value:1];
    original_present(buffer, selector, drawable);
}
NSWindow* window(void* handle) { return (__bridge NSWindow*)handle; }
}

extern "C" {
void night_install(bool with_handlers) {
    handlers = with_handlers;
    Method method = class_getInstanceMethod(CAMetalLayer.class, @selector(nextDrawable));
    original = reinterpret_cast<decltype(original)>(method_getImplementation(method));
    method_setImplementation(method, reinterpret_cast<IMP>(next));
}
void night_phase(const char* name) { const std::lock_guard lock(guard); phase = name; }
void night_hold(double milliseconds) {
    id<MTLDevice> device = MTLCreateSystemDefaultDevice();
    id<MTLCommandBuffer> sample = [[device newCommandQueue] commandBuffer];
    Method method = class_getInstanceMethod(object_getClass(sample), @selector(presentDrawable:));
    original_present = reinterpret_cast<decltype(original_present)>(method_getImplementation(method));
    method_setImplementation(method, reinterpret_cast<IMP>(present));
    hold = [device newSharedEvent];
    hold_after_close_ms = milliseconds;
}
// Leaves the window on the screen when the engine hides it for the close.
void night_keep_visible() {
    Method method = class_getInstanceMethod(NSWindow.class, @selector(orderOut:));
    method_setImplementation(method, imp_implementationWithBlock(^(NSWindow*, id) {}));
}
const char* night_slow() { static std::string copy; const std::lock_guard lock(guard); copy = slow; return copy.c_str(); }
void night_closing() {
    if (hold != nil) {
        id<MTLSharedEvent> event = hold;
        dispatch_after(dispatch_time(DISPATCH_TIME_NOW, int64_t(hold_after_close_ms * NSEC_PER_MSEC)),
                       dispatch_get_global_queue(QOS_CLASS_USER_INTERACTIVE, 0), ^{ event.signaledValue = 1; });
    } at_close = handlers ? acquired - presented : 0; close_began = CACurrentMediaTime(); }
const char* night_refusals() { static std::string copy; const std::lock_guard lock(guard); copy = refusals; return copy.c_str(); }
void night_read_counts(night_counts* out) {
    *out = {acquired, refused, presented, dropped, at_close, after_close, longest_after, longest_acquire};
}
void night_wait(double seconds) { @autoreleasepool { CFRunLoopRunInMode(kCFRunLoopDefaultMode, seconds, false); } }
void night_read_window(void* handle, night_window* out) { @autoreleasepool {
    NSWindow* w = window(handle); NSScreen* s = w.screen ?: NSScreen.mainScreen;
    const NSRect content = [w contentRectForFrameRect:w.frame];
    const NSSize view = w.contentView.frame.size;
    CAMetalLayer* layer = [w.contentView.layer isKindOfClass:CAMetalLayer.class] ? (CAMetalLayer*)w.contentView.layer : nil;
    for (NSView* child in w.contentView.subviews)
        if (layer == nil && [child.layer isKindOfClass:CAMetalLayer.class]) layer = (CAMetalLayer*)child.layer;
    CGDisplayModeRef mode = CGDisplayCopyDisplayMode(CGMainDisplayID());
    const double top = NSScreen.screens.firstObject.frame.size.height;
    *out = {content.origin.x, top - content.origin.y - view.height, view.width, view.height, w.backingScaleFactor,
        layer.drawableSize.width, layer.drawableSize.height, s.frame.size.width, s.frame.size.height, s.safeAreaInsets.top,
        s.frame.size.height - s.visibleFrame.size.height, w.visible, w.keyWindow, NSApp.active, w.miniaturized,
        (w.styleMask & NSWindowStyleMaskFullScreen) != 0, w.onActiveSpace, (w.occlusionState & NSWindowOcclusionStateVisible) == 0,
        (w.styleMask & NSWindowStyleMaskTitled) != 0, layer.displaySyncEnabled, uint32_t(w.windowNumber),
        int32_t(w.level), int32_t(CGDisplayModeGetWidth(mode)), int32_t(CGDisplayModeGetHeight(mode)), int32_t(CGDisplayModeGetPixelWidth(mode)), int32_t(CGDisplayModeGetRefreshRate(mode))};
    CGDisplayModeRelease(mode);
} }
// What lies over the window on the screen, by owner and layer only.
const char* night_above(void* handle) { @autoreleasepool {
    static std::string out; out.clear();
    NSArray* list = CFBridgingRelease(CGWindowListCopyWindowInfo(kCGWindowListOptionOnScreenAboveWindow, CGWindowID(window(handle).windowNumber)));
    for (NSDictionary* entry in list) {
        CGRect b; CGRectMakeWithDictionaryRepresentation((__bridge CFDictionaryRef)entry[(id)kCGWindowBounds], &b);
        if ([entry[(id)kCGWindowAlpha] doubleValue] <= 0 || b.size.width * b.size.height < 20000) continue;
        out += std::string([entry[(id)kCGWindowOwnerName] UTF8String] ?: "?") + "/" + std::to_string([entry[(id)kCGWindowLayer] intValue]) +
            "/" + std::to_string(int(b.size.width)) + "x" + std::to_string(int(b.size.height)) + " ";
    }
    return out.c_str();
} }
void night_watch_entry(void* handle, bool like_a_display) {
    stuck = like_a_display;
    NSNotificationCenter* center = NSNotificationCenter.defaultCenter;
    [center addObserverForName:NSWindowWillEnterFullScreenNotification object:window(handle) queue:nil usingBlock:^(NSNotification*) {
        entering = true; answered = false; entry_requests = 0; entry_took = 0; entry_began = CACurrentMediaTime();
    }];
    for (NSNotificationName name in @[NSWindowDidEnterFullScreenNotification, NSWindowWillExitFullScreenNotification, @"NSWindowDidFailToEnterFullScreenNotification"])
        [center addObserverForName:name object:window(handle) queue:nil usingBlock:^(NSNotification*) {
            if (entering) entry_took = (CACurrentMediaTime() - entry_began) * 1000;
            entering = false;
        }];
}
uint32_t night_entry(double* milliseconds) { *milliseconds = entry_took; return entry_requests; }
const char* night_frames(void* handle) { @autoreleasepool {
    static std::string out;
    NSWindow* w = window(handle);
    out = std::string("frame=") + NSStringFromRect(w.frame).UTF8String + " screen=" + NSStringFromRect(w.screen.frame).UTF8String +
        " first=" + NSStringFromRect(NSScreen.screens.firstObject.frame).UTF8String + " display=" + std::to_string(int(CGDisplayBounds(CGMainDisplayID()).size.height));
    return out.c_str();
} }
void night_notify(void* handle, const char* name) {
    [[NSNotificationCenter defaultCenter] postNotificationName:@(name) object:window(handle)];
}
// Another mode of the runner's own display, and back. Only for a hosted machine.
int night_switch_display(bool other) {
    static CGDisplayModeRef first = nullptr;
    const auto display = CGMainDisplayID();
    if (!other) return first ? CGDisplaySetDisplayMode(display, first, nullptr) : -1;
    first = CGDisplayCopyDisplayMode(display);
    CFArrayRef modes = CGDisplayCopyAllDisplayModes(display, nullptr);
    int result = -2;
    for (CFIndex i = 0; i < CFArrayGetCount(modes) && result != 0; ++i) {
        auto mode = (CGDisplayModeRef)CFArrayGetValueAtIndex(modes, i);
        if (CGDisplayModeGetWidth(mode) != CGDisplayModeGetWidth(first) && CGDisplayModeGetWidth(mode) >= 1024 &&
            CGDisplayModeIsUsableForDesktopGUI(mode))
            result = CGDisplaySetDisplayMode(display, mode, nullptr);
    }
    CFRelease(modes);
    return result;
}
void night_toggle(void* handle) { [window(handle) toggleFullScreen:nil]; }
// Lays a window of this process over the game's, without taking the focus.
void night_cover(void* handle, bool on) { @autoreleasepool {
    static NSWindow* cover;
    if (!on) { [cover orderOut:nil]; cover = nil; return; }
    cover = [[NSWindow alloc] initWithContentRect:NSInsetRect(window(handle).frame, -20, -20) styleMask:NSWindowStyleMaskBorderless
                                          backing:NSBackingStoreBuffered defer:NO];
    cover.releasedWhenClosed = NO; cover.level = NSFloatingWindowLevel; cover.backgroundColor = NSColor.darkGrayColor; cover.opaque = YES;
    [cover orderFrontRegardless];
} }
void night_press_close(void* handle) { [window(handle) performClose:nil]; }
void night_zoom(void* handle) { [window(handle) zoom:nil]; }
void night_miniaturize(void* handle, bool down) { if (down) [window(handle) miniaturize:nil]; else [window(handle) deminiaturize:nil]; }
}
