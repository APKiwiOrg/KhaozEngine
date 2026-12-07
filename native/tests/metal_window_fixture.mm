#include "metal_window_fixture.hpp"

#include "gpu/metal/cocoa_frame_drawable.hpp"
#include "gpu/presentation/windowed_api.hpp"

#import <Metal/Metal.h>
#import <QuartzCore/CAMetalLayer.h>

#include <bit>

@interface MetalReceiptLayer : CAMetalLayer
@property(nonatomic, strong) id<MTLSharedEvent> presentGate;
@property(nonatomic) metal_test_drawable_binding scheduledPresent;
@end

@implementation MetalReceiptLayer
@end

@interface MetalReceiptCommandBuffer : NSObject
@property(nonatomic, strong) id<MTLCommandBuffer> commands;
@property(nonatomic, strong) MetalReceiptLayer* layer;
@end

@implementation MetalReceiptCommandBuffer
- (void)presentDrawable:(id<MTLDrawable>)drawable {
    [self.commands presentDrawable:drawable];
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
    if (![layer isKindOfClass:[MetalReceiptLayer class]])
        return NS::RetainPtr(&commands);

    auto* proxy = [MetalReceiptCommandBuffer new];
    proxy.commands = (__bridge id<MTLCommandBuffer>)&commands;
    proxy.layer = layer;
    if (auto gate = layer.presentGate) {
        layer.presentGate = nil;
        [proxy.commands encodeWaitForEvent:gate value:1];
    }
    return NS::TransferPtr((__bridge_retained MTL::CommandBuffer*)proxy);
}

template <bool attached, bool split, bool framebuffer_only>
khaoz_gpu_handle create_window(const khaoz_gpu_device_windowed_desc& request, khaoz::gpu::device_open_options options,
                               std::unique_ptr<khaoz::gpu::window_lease> lease) {
    using namespace khaoz::gpu;
    using namespace khaoz::metal;
    if (options.window_admission_only)
        return admit_cocoa_window(options, std::move(lease));
    if constexpr (!attached) {
        auto host = lease->host();
        host.cocoa = [](const window_host& owner) {
            return cocoa_window_target{cocoa_target_kind::metal_layer,
                                       std::bit_cast<void*>(static_cast<uintptr_t>(owner.window))};
        };
        lease = std::make_unique<window_lease>(host, host.kind);
    }
    return open_cocoa_frame_device(request.startup.legacy, options, std::move(lease),
                                   {split, framebuffer_only, !attached, attached ? nullptr : observe_present_buffer});
}

} // namespace

void* KHAOZ_CALL khaoz_test_metal_new_layer() { return (__bridge_retained void*)[MetalReceiptLayer new]; }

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
