#import <AppKit/AppKit.h>
#import <CoreGraphics/CoreGraphics.h>
#import <Metal/Metal.h>
#import <QuartzCore/CAMetalLayer.h>

#include <atomic>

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
    std::atomic<double> presentedTime;
    NSUInteger drawableId;
}
@end

@implementation PresentReceipt
@end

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
        receipt->drawableId = drawable.drawableID;
        [drawable addPresentedHandler:^(id<MTLDrawable> actual) {
          @autoreleasepool {
              if (actual.drawableID == receipt->drawableId)
                  receipt->presentedTime.store(actual.presentedTime);
          }
        }];
        return (__bridge_retained void*)receipt;
    }
}

uint64_t probe_drawable_id(void* receiptHandle) { return ((__bridge PresentReceipt*)receiptHandle)->drawableId; }

double probe_presented_time(void* receiptHandle) {
    return ((__bridge PresentReceipt*)receiptHandle)->presentedTime.load();
}

void probe_release_receipt(void* receiptHandle) { (void)(__bridge_transfer PresentReceipt*)receiptHandle; }

void probe_close_window(void* windowHandle) {
    @autoreleasepool {
        NSWindow* window = (__bridge_transfer NSWindow*)windowHandle;
        [window close];
    }
}

} // extern "C"
