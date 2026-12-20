#import <AppKit/AppKit.h>
#import <CoreGraphics/CoreGraphics.h>
#import <Metal/Metal.h>
#import <QuartzCore/CAMetalLayer.h>

#include <atomic>
#include <cstdio>

@interface ProbeLayer : CAMetalLayer
@property(nonatomic, weak) id<CAMetalDrawable> lastDrawable;
@end

@implementation ProbeLayer
- (id<CAMetalDrawable>)nextDrawable {
    id<CAMetalDrawable> drawable = [super nextDrawable];
    self.lastDrawable = drawable;
    return drawable;
}
@end

@interface PresentReceipt : NSObject {
  @public
    std::atomic<bool> called;
    double presentedTime;
    NSUInteger expectedDrawableId;
    NSUInteger presentedDrawableId;
}
@end

@implementation PresentReceipt
@end

namespace {
const char* session_flag(CFDictionaryRef session, CFStringRef key) {
    const auto* value = session == nullptr ? nullptr : CFDictionaryGetValue(session, key);
    if (value == nullptr || CFGetTypeID(value) != CFBooleanGetTypeID())
        return "unknown";
    return CFBooleanGetValue(static_cast<CFBooleanRef>(value)) ? "true" : "false";
}
} // namespace

extern "C" {

bool probe_display_active() {
    const auto display = CGMainDisplayID();
    return display != kCGNullDirectDisplay && CGDisplayIsActive(display);
}

bool probe_session_available() {
    CFDictionaryRef session = CGSessionCopyCurrentDictionary();
    if (session == nullptr)
        return false;
    CFRelease(session);
    return true;
}

void* probe_open_window() {
    @autoreleasepool {
        if (![NSThread isMainThread])
            return nullptr;
        if (NSApp == nil) {
            NSApplication* app = [NSApplication sharedApplication];
            if (app == nil)
                return nullptr;
            [app setActivationPolicy:NSApplicationActivationPolicyAccessory];
            [app finishLaunching];
        }
        auto* window = [[NSWindow alloc] initWithContentRect:NSMakeRect(40, 40, 160, 120)
                                                   styleMask:NSWindowStyleMaskTitled
                                                     backing:NSBackingStoreBuffered
                                                       defer:NO];
        window.releasedWhenClosed = NO;
        [window orderFrontRegardless];
        return (__bridge_retained void*)window;
    }
}

bool probe_install_layer(void* windowHandle) {
    @autoreleasepool {
        NSView* view = ((__bridge NSWindow*)windowHandle).contentView;
        ProbeLayer* layer = [ProbeLayer layer];
        view.layer = layer;
        view.wantsLayer = YES;
        return layer != nil && view.layer == layer;
    }
}

uint64_t probe_device_id(void* windowHandle) {
    @autoreleasepool {
        NSView* view = ((__bridge NSWindow*)windowHandle).contentView;
        return ((ProbeLayer*)view.layer).device.registryID;
    }
}

const char* probe_device_class(void* windowHandle) {
    @autoreleasepool {
        NSView* view = ((__bridge NSWindow*)windowHandle).contentView;
        return object_getClassName(((ProbeLayer*)view.layer).device);
    }
}

void probe_log_window_state(void* windowHandle) {
    @autoreleasepool {
        auto* window = (__bridge NSWindow*)windowHandle;
        auto* layer = (ProbeLayer*)window.contentView.layer;
        const auto bounds = layer.bounds;
        const auto drawableSize = layer.drawableSize;
        CFDictionaryRef session = CGSessionCopyCurrentDictionary();
        std::printf("windowVisible=%d occlusionVisible=%d hasScreen=%d "
                    "backingScaleFactor=%.3f "
                    "layerBounds=%.3f,%.3f,%.3f,%.3f contentsScale=%.3f "
                    "drawableSize=%.3fx%.3f "
                    "onConsole=%s screenLocked=%s\n",
                    window.isVisible, (window.occlusionState & NSWindowOcclusionStateVisible) != 0,
                    window.screen != nil, window.backingScaleFactor, bounds.origin.x, bounds.origin.y,
                    bounds.size.width, bounds.size.height, layer.contentsScale, drawableSize.width, drawableSize.height,
                    session_flag(session, kCGSessionOnConsoleKey),
                    session_flag(session, CFSTR("CGSSessionScreenIsLocked")));
        if (session != nullptr)
            CFRelease(session);
        std::fflush(stdout);
    }
}

void probe_pump() {
    @autoreleasepool {
        CFRunLoopRunInMode(kCFRunLoopDefaultMode, 0.01, false);
        for (int remaining = 64; remaining > 0; --remaining) {
            NSEvent* event = [NSApp nextEventMatchingMask:NSEventMaskAny
                                                untilDate:[NSDate distantPast]
                                                   inMode:NSDefaultRunLoopMode
                                                  dequeue:YES];
            if (event == nil)
                break;
            [NSApp sendEvent:event];
        }
        [NSApp updateWindows];
    }
}

void* probe_watch_drawable(void* windowHandle) {
    @autoreleasepool {
        NSView* view = ((__bridge NSWindow*)windowHandle).contentView;
        id<CAMetalDrawable> drawable = ((ProbeLayer*)view.layer).lastDrawable;
        if (drawable == nil)
            return nullptr;
        PresentReceipt* receipt = [PresentReceipt new];
        receipt->expectedDrawableId = drawable.drawableID;
        [drawable addPresentedHandler:^(id<MTLDrawable> actual) {
          @autoreleasepool {
              receipt->presentedDrawableId = actual.drawableID;
              receipt->presentedTime = actual.presentedTime;
              receipt->called.store(true, std::memory_order_release);
          }
        }];
        return (__bridge_retained void*)receipt;
    }
}

uint64_t probe_drawable_id(void* receiptHandle) {
    return ((__bridge PresentReceipt*)receiptHandle)->expectedDrawableId;
}

bool probe_try_read_presentation(void* receiptHandle, uint64_t* drawableId, double* presentedTime) {
    auto* receipt = (__bridge PresentReceipt*)receiptHandle;
    if (!receipt->called.load(std::memory_order_acquire))
        return false;
    *drawableId = receipt->presentedDrawableId;
    *presentedTime = receipt->presentedTime;
    return true;
}

void probe_release_receipt(void* receiptHandle) { (void)(__bridge_transfer PresentReceipt*)receiptHandle; }

void probe_close_window(void* windowHandle) {
    @autoreleasepool {
        NSWindow* window = (__bridge_transfer NSWindow*)windowHandle;
        [window close];
    }
}

} // extern "C"
