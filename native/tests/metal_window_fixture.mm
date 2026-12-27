#include "metal_window_fixture.hpp"

#include "gpu/metal/cocoa_frame_drawable.hpp"
#include "gpu/metal/window_retirement.hpp"
#include "gpu/presentation/windowed_api.hpp"

#import <Metal/Metal.h>
#import <QuartzCore/CAMetalLayer.h>
#import <objc/runtime.h>

#include <bit>

@interface ControlledMetalDrawable : NSObject <CAMetalDrawable>
@property(nonatomic, strong) id<CAMetalDrawable> nativeDrawable;
@property(nonatomic) NSUInteger drawableID;
@property(nonatomic, copy) MTLDrawablePresentedHandler handler;
@end

@implementation ControlledMetalDrawable
- (id<MTLTexture>)texture {
    return self.nativeDrawable.texture;
}

- (CAMetalLayer*)layer {
    return self.nativeDrawable.layer;
}

- (CFTimeInterval)presentedTime {
    return 0;
}

- (void)present {
    [self.nativeDrawable present];
}

- (void)presentAtTime:(CFTimeInterval)time {
    [self.nativeDrawable presentAtTime:time];
}

- (void)presentAfterMinimumDuration:(CFTimeInterval)duration {
    [self.nativeDrawable presentAfterMinimumDuration:duration];
}

- (void)addPresentedHandler:(MTLDrawablePresentedHandler)handler {
    self.handler = handler;
}
@end

@interface MetalReceiptLayer : CAMetalLayer
@property(nonatomic, strong) id<MTLSharedEvent> presentGate;
@property(nonatomic, copy) void (^beforePresent)();
@property(nonatomic) metal_test_drawable_binding scheduledPresent;
@property(nonatomic) BOOL controlsPresentedHandler;
@property(nonatomic) NSUInteger drawableSequence;
@property(nonatomic, strong) ControlledMetalDrawable* observedDrawable;
@property(nonatomic, strong) id<CAMetalDrawable> recycledDrawable;
@property(nonatomic, strong) CAMetalLayer* readableDrawableLayer;
@property(nonatomic) uintptr_t acquiredDrawableTexture;
@property(nonatomic) BOOL traceActiveAtPresent;
@end

@implementation MetalReceiptLayer
- (BOOL)holdDrawableForReuse {
    self.recycledDrawable = [super nextDrawable];
    return self.recycledDrawable != nil;
}

- (BOOL)supplyReadableDrawable {
    auto* source = [CAMetalLayer new];
    source.device = self.device;
    source.pixelFormat = self.pixelFormat;
    source.drawableSize = self.drawableSize;
    source.framebufferOnly = NO;
    self.readableDrawableLayer = source;
    self.recycledDrawable = [source nextDrawable];
    return self.recycledDrawable != nil && !self.recycledDrawable.texture.isFramebufferOnly;
}

- (id<CAMetalDrawable>)nextDrawable {
    auto drawable = self.recycledDrawable;
    self.recycledDrawable = nil;
    if (drawable == nil)
        drawable = [super nextDrawable];
    self.acquiredDrawableTexture = std::bit_cast<uintptr_t>((__bridge void*)drawable.texture);
    if (drawable == nil || !self.controlsPresentedHandler)
        return drawable;
    auto* observed = [ControlledMetalDrawable new];
    observed.nativeDrawable = drawable;
    observed.drawableID = ++self.drawableSequence;
    self.observedDrawable = observed;
    return observed;
}
@end

uint32_t KHAOZ_CALL khaoz_test_metal_hold_drawable_for_reuse(void* layer) {
    @autoreleasepool {
        return [(__bridge MetalReceiptLayer*)layer holdDrawableForReuse] ? 1u : 0u;
    }
}

uint32_t KHAOZ_CALL khaoz_test_metal_supply_readable_drawable(void* layer) {
    @autoreleasepool {
        return [(__bridge MetalReceiptLayer*)layer supplyReadableDrawable] ? 1u : 0u;
    }
}

uintptr_t KHAOZ_CALL khaoz_test_metal_acquired_drawable_texture(void* layer) {
    return ((__bridge MetalReceiptLayer*)layer).acquiredDrawableTexture;
}

uint32_t KHAOZ_CALL khaoz_test_metal_trace_active_at_present(void* layer) {
    return ((__bridge MetalReceiptLayer*)layer).traceActiveAtPresent ? 1u : 0u;
}

@interface MetalReceiptCommandBuffer : NSObject
@property(nonatomic, strong) id<MTLCommandBuffer> commands;
@property(nonatomic, strong) MetalReceiptLayer* layer;
@end

@implementation MetalReceiptCommandBuffer
- (void)presentDrawable:(id<MTLDrawable>)drawable {
    if (auto callback = self.layer.beforePresent) {
        self.layer.beforePresent = nil;
        callback();
    }
    id<MTLDrawable> native = drawable;
    if (self.layer.controlsPresentedHandler)
        native = ((ControlledMetalDrawable*)drawable).nativeDrawable;
    self.layer.traceActiveAtPresent = [MTLCaptureManager sharedCaptureManager].isCapturing;
    [self.commands presentDrawable:native];
    self.layer.scheduledPresent = metal_test_drawable_binding{
        drawable.drawableID, std::bit_cast<uintptr_t>((__bridge void*)self.commands.commandQueue)};
}

- (id)forwardingTargetForSelector:(SEL)selector {
    return [self.commands respondsToSelector:selector] ? self.commands : [super forwardingTargetForSelector:selector];
}
@end

namespace {

NS::SharedPtr<MTL::CommandBuffer> observe_present_buffer(void* host, MTL::CommandBuffer& commands) {
    auto* layer = (__bridge MetalReceiptLayer*)host;
    auto* proxy = [MetalReceiptCommandBuffer new];
    proxy.commands = (__bridge id<MTLCommandBuffer>)&commands;
    proxy.layer = layer;
    if (auto gate = layer.presentGate) {
        layer.presentGate = nil;
        [proxy.commands encodeWaitForEvent:gate value:1];
    }
    return NS::TransferPtr((__bridge_retained MTL::CommandBuffer*)proxy);
}

void observe_test_retirement(void*, MTL::CommandBuffer& buffer,
                             const std::shared_ptr<khaoz::metal::drawable_release>& held) {
    const auto complete = [held] { held->report(); };
    buffer.addCompletedHandler(^(MTL::CommandBuffer*) {
      complete();
    });
}

template <bool attached, bool split, bool framebuffer_only>
khaoz_gpu_handle create_window(const khaoz_gpu_device_windowed_desc& request, khaoz::gpu::device_open_options options,
                               std::unique_ptr<khaoz::gpu::window_lease> lease) {
    using namespace khaoz::gpu;
    using namespace khaoz::metal;
    if (options.window_admission_only)
        return admit_cocoa_window(options, std::move(lease));
    cocoa_frame_policy policy{split, framebuffer_only, !attached};
    if constexpr (!attached) {
        auto host = lease->host();
        __unsafe_unretained id object = (__bridge id)std::bit_cast<void*>(static_cast<uintptr_t>(host.window));
        if (object_getClass(object) == [MetalReceiptLayer class]) {
            policy.decorate_present_buffer = observe_present_buffer;
            if (!((MetalReceiptLayer*)object).controlsPresentedHandler)
                policy.observe_retirement = observe_test_retirement;
        }
        host.cocoa = [](const window_host& owner) {
            return cocoa_window_target{cocoa_target_kind::metal_layer,
                                       std::bit_cast<void*>(static_cast<uintptr_t>(owner.window))};
        };
        lease = std::make_unique<window_lease>(host, host.kind);
    }
    return open_cocoa_frame_device(request.startup.legacy, options, std::move(lease), policy);
}

} // namespace

void* KHAOZ_CALL khaoz_test_metal_new_layer() { return (__bridge_retained void*)[MetalReceiptLayer new]; }

void khaoz_test_metal_before_present(void* host, void (^callback)()) {
    auto* layer = (__bridge MetalReceiptLayer*)host;
    layer.beforePresent = callback;
}

void KHAOZ_CALL khaoz_test_metal_on_before_present(void* host, void(KHAOZ_CALL* callback)(void*), void* context) {
    if (callback == nullptr) {
        khaoz_test_metal_before_present(host, nil);
        return;
    }
    khaoz_test_metal_before_present(host, ^{
      callback(context);
    });
}

void khaoz_test_metal_control_presented_handler(void* host) {
    ((__bridge MetalReceiptLayer*)host).controlsPresentedHandler = YES;
}

void* khaoz_test_metal_take_observed_drawable(void* host) {
    @autoreleasepool {
        auto* layer = (__bridge MetalReceiptLayer*)host;
        auto* drawable = layer.observedDrawable;
        layer.observedDrawable = nil;
        return (__bridge_retained void*)drawable;
    }
}

void khaoz_test_metal_release_observed_drawable(void* drawable) {
    static_cast<void>((__bridge_transfer ControlledMetalDrawable*)drawable);
}

void khaoz_test_metal_return_image(void* drawable) {
    @autoreleasepool {
        ((__bridge ControlledMetalDrawable*)drawable).nativeDrawable = nil;
    }
}

bool khaoz_test_metal_deliver_presented(metal_test_presented_callback callback) {
    const auto [source, reported] = callback;
    auto* drawable = (__bridge ControlledMetalDrawable*)source;
    auto handler = drawable.handler;
    if (handler == nil)
        return false;
    handler((__bridge ControlledMetalDrawable*)reported);
    return true;
}

void* KHAOZ_CALL khaoz_test_metal_hold_present(void* host) {
    auto* layer = (__bridge MetalReceiptLayer*)host;
    auto gate = [layer.device newSharedEvent];
    layer.presentGate = gate;
    return (__bridge_retained void*)gate;
}

void KHAOZ_CALL khaoz_test_metal_scheduled_present(void* host, metal_test_drawable_binding* result) {
    auto* layer = (__bridge MetalReceiptLayer*)host;
    *result = layer.scheduledPresent;
}

khaoz_status KHAOZ_CALL khaoz_test_open_metal_layer(const khaoz_gpu_device_windowed_desc* request,
                                                    khaoz_gpu_handle* owner, khaoz_gpu_refusal* refusal) {
    return khaoz::gpu::create_windowed_device(request, owner, refusal, create_window<false, true, true>);
}

khaoz_status KHAOZ_CALL khaoz_test_open_metal_readback_layer(const khaoz_gpu_device_windowed_desc* request,
                                                             khaoz_gpu_handle* owner, khaoz_gpu_refusal* refusal,
                                                             uint32_t split) {
    const auto open = split != 0 ? create_window<false, true, false> : create_window<false, false, false>;
    return khaoz::gpu::create_windowed_device(request, owner, refusal, open);
}

khaoz_status KHAOZ_CALL khaoz_test_open_metal_window(const khaoz_gpu_device_windowed_desc* request,
                                                     khaoz_gpu_handle* owner, khaoz_gpu_refusal* refusal) {
    return khaoz::gpu::create_windowed_device(request, owner, refusal, create_window<true, true, true>);
}
