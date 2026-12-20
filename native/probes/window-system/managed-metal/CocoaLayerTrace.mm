#include "CocoaLayerTrace.hpp"

#import <Foundation/Foundation.h>
#import <Metal/Metal.h>
#import <QuartzCore/CATransform3D.h>
#import <objc/runtime.h>

#include <cmath>
#include <cstring>
#include <initializer_list>
#include <mutex>
#include <vector>

namespace {

struct setter_hook {
    Method method;
    IMP original;
    IMP observer;
};

struct layer_event {
    __weak CAMetalLayer* layer;
    SEL selector;
    double at;
    int frame;
    NSNumber* drawable;
    id value;
};

std::vector<setter_hook> hooks;
std::mutex gate;
std::vector<layer_event> events;
CAMetalLayer* selected;
int frame;
NSNumber* current_drawable;
NSDictionary* first_acquire;
NSDictionary* pending_tree;
size_t pending_begin;

NSDictionary* geometry(CALayer* layer) {
    const auto bounds = layer.bounds;
    const auto position = layer.position;
    return @{
        @"bounds" : @[ @(bounds.origin.x), @(bounds.origin.y), @(bounds.size.width), @(bounds.size.height) ],
        @"position" : @[ @(position.x), @(position.y) ],
        @"contentsScale" : @(layer.contentsScale),
        @"hasContents" : @(layer.contents != nil),
        @"hidden" : @(layer.hidden),
        @"opacity" : @(layer.opacity),
        @"needsDisplay" : @(layer.needsDisplay),
        @"animationKeys" : layer.animationKeys ?: @[]
    };
}

NSDictionary* presentation_tree(CAMetalLayer* layer) {
    // The presentation copy only supports CALayer state. Reading Metal-specific properties on it can crash.
    CALayer* presentation = layer.presentationLayer;
    return @{
        @"model" : geometry(layer),
        @"presentation" : presentation == nil ? [NSNull null] : geometry(presentation),
        @"sameContents" : @(presentation != nil && presentation.contents == layer.contents)
    };
}

id describe(BOOL value) { return @(value); }
id describe(NSUInteger value) { return @(value); }
id describe(unsigned int value) { return @(value); }
id describe(CGFloat value) { return std::isfinite(value) ? @(value) : (id) @(value).stringValue; }
id describe(float value) { return describe(static_cast<CGFloat>(value)); }
id describe(CGSize size) { return @[ @(size.width), @(size.height) ]; }
id describe(CGPoint point) { return @[ @(point.x), @(point.y) ]; }
id describe(CGRect rect) { return @[ describe(rect.origin), describe(rect.size) ]; }
id describe(id object) { return @(object != nil); }
id describe(CGColorSpaceRef space) { return @(space != nullptr); }
id describe(CGColorRef color) { return @(color != nullptr); }
id describe(CGPathRef path) { return @(path != nullptr); }
id describe(CATransform3D transform) { return [NSValue valueWithCATransform3D:transform].description; }

template <class T> void observe_setter(SEL selector) {
    Class type = [CAMetalLayer class];
    Method method = class_getInstanceMethod(type, selector);
    if (method == nullptr)
        return;
    const auto original = method_getImplementation(method);
    IMP observer = imp_implementationWithBlock(^(CAMetalLayer* layer, T value) {
      {
          const std::lock_guard lock(gate);
          if (selected == nil || layer == selected)
              events.push_back({layer, selector, CACurrentMediaTime(), frame, current_drawable, describe(value)});
      }
      reinterpret_cast<void (*)(CAMetalLayer*, SEL, T)>(original)(layer, selector, value);
    });
    // Override inherited setters on CAMetalLayer alone so unrelated AppKit layers keep their implementations.
    class_replaceMethod(type, selector, observer, method_getTypeEncoding(method));
    hooks.push_back({class_getInstanceMethod(type, selector), original, observer});
}

template <class T> void observe_group(std::initializer_list<SEL> selectors) {
    for (SEL selector : selectors)
        observe_setter<T>(selector);
}

void observe_setters() {
    observe_group<id>({ @selector(setDevice:), @selector(setEDRMetadata:), @selector(setDeveloperHUDProperties:) });
    observe_group<NSUInteger>({ @selector(setPixelFormat:), @selector(setMaximumDrawableCount:) });
    observe_group<BOOL>({
        @selector(setFramebufferOnly:), @selector(setPresentsWithTransaction:),
            @selector(setWantsExtendedDynamicRangeContent:), @selector(setDisplaySyncEnabled:),
            @selector(setAllowsNextDrawableTimeout:)
    });
    observe_setter<CGSize>(@selector(setDrawableSize:));
    observe_setter<CGColorSpaceRef>(@selector(setColorspace:));

    observe_group<CGFloat>({
        @selector(setContentsScale:), @selector(setZPosition:), @selector(setAnchorPointZ:),
            @selector(setContentsHeadroom:), @selector(setCornerRadius:), @selector(setBorderWidth:),
            @selector(setRasterizationScale:), @selector(setShadowRadius:), @selector(setBeginTime:),
            @selector(setDuration:), @selector(setTimeOffset:), @selector(setRepeatDuration:)
    });
    observe_group<float>({
        @selector(setOpacity:), @selector(setMinificationFilterBias:), @selector(setShadowOpacity:),
            @selector(setSpeed:), @selector(setRepeatCount:)
    });
    observe_group<CGRect>(
        { @selector(setBounds:), @selector(setFrame:), @selector(setContentsRect:), @selector(setContentsCenter:) });
    observe_group<CGPoint>({ @selector(setPosition:), @selector(setAnchorPoint:) });
    observe_group<CATransform3D>({ @selector(setTransform:), @selector(setSublayerTransform:) });
    observe_group<BOOL>({
        @selector(setHidden:), @selector(setDoubleSided:), @selector(setGeometryFlipped:), @selector(setMasksToBounds:),
            @selector(setWantsDynamicContentScaling:), @selector(setOpaque:), @selector(setNeedsDisplayOnBoundsChange:),
            @selector(setDrawsAsynchronously:), @selector(setAllowsEdgeAntialiasing:),
            @selector(setAllowsGroupOpacity:), @selector(setShouldRasterize:), @selector(setAutoreverses:)
    });
    observe_group<id>({
        @selector(setSublayers:), @selector(setMask:), @selector(setContents:), @selector(setContentsGravity:),
            @selector(setContentsFormat:), @selector(setToneMapMode:), @selector(setPreferredDynamicRange:),
            @selector(setMinificationFilter:), @selector(setMagnificationFilter:), @selector(setCornerCurve:),
            @selector(setCompositingFilter:), @selector(setFilters:), @selector(setBackgroundFilters:),
            @selector(setLayoutManager:), @selector(setActions:), @selector(setName:), @selector(setDelegate:),
            @selector(setStyle:), @selector(setFillMode:)
    });
    observe_group<CGColorRef>(
        { @selector(setBorderColor:), @selector(setBackgroundColor:), @selector(setShadowColor:) });
    observe_group<unsigned int>({ @selector(setEdgeAntialiasingMask:), @selector(setAutoresizingMask:) });
    observe_setter<NSUInteger>(@selector(setMaskedCorners:));
    observe_setter<CGSize>(@selector(setShadowOffset:));
    observe_setter<CGPathRef>(@selector(setShadowPath:));
}

} // namespace

namespace layer_trace {

void watch(CAMetalLayer* layer) {
    if (hooks.empty())
        return;
    const std::lock_guard lock(gate);
    selected = layer;
}

void will_acquire(CAMetalLayer* layer) {
    if (selected == nil)
        return;
    if (first_acquire == nil)
        pending_tree = presentation_tree(layer);
    const std::lock_guard lock(gate);
    current_drawable = nil;
    events.push_back({ layer, @selector(nextDrawable), CACurrentMediaTime(), frame, nil, nil });
}

void acquired(id<CAMetalDrawable> drawable) {
    if (selected == nil)
        return;
    NSNumber* identity = drawable == nil ? nil : @(drawable.drawableID);
    NSNumber* only = first_acquire == nil && drawable != nil ? @(drawable.texture.framebufferOnly) : nil;
    const std::lock_guard lock(gate);
    current_drawable = identity;
    for (size_t index = pending_begin; index < events.size(); ++index) {
        if (events[index].drawable == nil)
            events[index].drawable = identity;
    }
    pending_begin = events.size();
    if (first_acquire == nil && drawable != nil) {
        NSMutableDictionary* tree = [pending_tree mutableCopy];
        tree[@"frame"] = @(frame);
        tree[@"drawable"] = identity;
        tree[@"framebufferOnly"] = only;
        first_acquire = tree;
    }
}

void present(id<MTLDrawable> drawable) {
    if (selected == nil || ![drawable respondsToSelector:@selector(layer)] ||
        ((id<CAMetalDrawable>)drawable).layer != selected)
        return;
    NSNumber* identity = @(drawable.drawableID);
    const std::lock_guard lock(gate);
    current_drawable = identity;
    events.push_back({ selected, @selector(presentDrawable:), CACurrentMediaTime(), frame, identity, nil });
}

} // namespace layer_trace

extern "C" {

void smoke_start_layer_trace() {
    @autoreleasepool {
        observe_setters();
    }
}

void smoke_set_trace_frame(int index) {
    const std::lock_guard lock(gate);
    pending_begin = events.size();
    frame = index;
    current_drawable = nil;
}

char* smoke_copy_layer_trace() {
    @autoreleasepool {
        auto* rows = [NSMutableArray array];
        {
            const std::lock_guard lock(gate);
            for (const auto& event : events) {
                if (selected == nil || event.layer != selected)
                    continue;
                [rows addObject:@{
                    @"selector" : NSStringFromSelector(event.selector),
                    @"at" : @(event.at),
                    @"frame" : @(event.frame),
                    @"drawable" : event.drawable ?: [NSNull null],
                    @"value" : event.value ?: [NSNull null]
                }];
            }
        }
        NSDictionary* trace = @{@"events" : rows, @"firstAcquire" : first_acquire ?: [NSNull null]};
        NSData* encoded = [NSJSONSerialization dataWithJSONObject:trace options:0 error:nil];
        if (encoded == nil)
            return nullptr;
        return strdup([[NSString alloc] initWithData:encoded encoding:NSUTF8StringEncoding].UTF8String);
    }
}

void smoke_stop_layer_trace() {
    for (const auto& hook : hooks) {
        method_setImplementation(hook.method, hook.original);
        imp_removeBlock(hook.observer);
    }
    hooks.clear();
    const std::lock_guard lock(gate);
    events.clear();
    selected = nil;
    current_drawable = nil;
    first_acquire = nil;
    pending_tree = nil;
    pending_begin = 0;
    frame = 0;
}

} // extern "C"
