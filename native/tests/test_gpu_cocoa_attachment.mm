#include "gpu/dispatch.hpp"
#include "gpu/metal/cocoa_attachment.hpp"

#import <AppKit/AppKit.h>
#import <QuartzCore/CAMetalLayer.h>

#include <doctest/doctest.h>

@interface AttachmentTestView : NSView
@property(nonatomic) BOOL declinesLayer;
@end

@implementation AttachmentTestView
- (void)setLayer:(CALayer*)layer {
    if (!self.declinesLayer || layer == nil)
        [super setLayer:layer];
}
@end

namespace {
using namespace khaoz::gpu;
using khaoz::metal::cocoa_attachment;

struct cocoa_host {
    NSView* view{};
    CAMetalLayer* layer{};
    CALayer* released_with_layer{};
    bool released_with_wants_layer{};
    bool held{};
};

std::unique_ptr<window_lease> lease_for(cocoa_host& state) {
    window_host host{.owner = std::this_thread::get_id(),
                     .kind = KHAOZ_GPU_WINDOW_COCOA,
                     .pixels = {320, 200, false, 0},
                     .context = &state,
                     .retain =
                         [](const window_host& owner, window_acquisition& acquisition) {
                             auto& state = *static_cast<cocoa_host*>(owner.context);
                             state.held = true;
                             acquisition.acquired();
                         },
                     .release =
                         [](const window_host& owner) noexcept {
                             auto& state = *static_cast<cocoa_host*>(owner.context);
                             state.released_with_layer = state.view.layer;
                             state.released_with_wants_layer = state.view.wantsLayer;
                             state.held = false;
                         },
                     .cocoa =
                         [](const window_host& owner) {
                             const auto& state = *static_cast<cocoa_host*>(owner.context);
                             if (state.layer != nil)
                                 return cocoa_window_target{cocoa_target_kind::metal_layer,
                                                            (__bridge void*)state.layer};
                             return cocoa_window_target{cocoa_target_kind::content_view, (__bridge void*)state.view};
                         }};
    return std::make_unique<window_lease>(host, host.kind);
}

TEST_SUITE("GpuCocoaAttachment") {
    TEST_CASE("CocoaCustodyPreservesHostMetalLayers") {
        @autoreleasepool {
            cocoa_host state{.view = [NSView new]};
            auto* layer = [CAMetalLayer layer];
            state.view.layer = layer;
            state.view.wantsLayer = YES;
            REQUIRE((state.view.layer == layer));
            SUBCASE("provider target") { state.layer = layer; }
            SUBCASE("existing view backing layer") {}
            {
                const cocoa_attachment attachment{lease_for(state)};
                CHECK(state.held);
                CHECK(attachment.layer() == (__bridge void*)layer);
            }
            CHECK_FALSE(state.held);
            CHECK((state.view.layer == layer));
            CHECK((state.released_with_layer == layer));
            CHECK(state.released_with_wants_layer);
        }
    }

    TEST_CASE("CocoaCustodyRetiresOnlyItsAttachmentBeforeReturningTheHost") {
        @autoreleasepool {
            cocoa_host state{.view = [NSView new]};
            CALayer* replacement = nil;
            {
                const cocoa_attachment attachment{lease_for(state)};
                REQUIRE(state.held);
                REQUIRE(attachment.layer() != nullptr);
                CHECK((__bridge void*)state.view.layer == attachment.layer());
                CHECK(state.view.wantsLayer);
                SUBCASE("restore original backing state") {}
                SUBCASE("leave a replacement installed by the host") {
                    replacement = [CALayer layer];
                    state.view.layer = replacement;
                }
            }
            CHECK_FALSE(state.held);
            CHECK((state.view.layer == replacement));
            CHECK((state.released_with_layer == replacement));
            CHECK(state.released_with_wants_layer == (replacement != nil));
        }
    }

    TEST_CASE("CocoaCustodyCanRecreateAfterAnAttachmentRefusal") {
        @autoreleasepool {
            auto* view = [AttachmentTestView new];
            cocoa_host state{.view = view};
            khaoz_gpu_refusal refusal{};
            SUBCASE("the view declines installation") { view.declinesLayer = YES; }
            SUBCASE("the view already hosts an incompatible layer") {
                view.layer = [CALayer layer];
                view.wantsLayer = YES;
            }
            auto* original = view.layer;
            const BOOL wanted = view.wantsLayer;
            CHECK(call(&refusal, [&] { const cocoa_attachment attachment{lease_for(state)}; }) ==
                  KHAOZ_ERROR_UNSUPPORTED);
            CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_COCOA_LAYER_UNAVAILABLE);
            CHECK(refusal.actual_kind == KHAOZ_GPU_WINDOW_COCOA);
            CHECK(refusal.invalid_value == KHAOZ_GPU_BACKEND_METAL);
            CHECK_FALSE(state.held);
            CHECK((view.layer == original));
            CHECK(view.wantsLayer == wanted);

            view.declinesLayer = NO;
            view.wantsLayer = NO;
            view.layer = nil;
            const cocoa_attachment recreated{lease_for(state)};
            CHECK(recreated.layer() != nullptr);
            CHECK((__bridge void*)view.layer == recreated.layer());
        }
    }

    TEST_CASE("CocoaAdmissionReturnsNoDeviceAndPreservesProvisionalRefusal") {
        @autoreleasepool {
            cocoa_host state{.view = [NSView new]};
            khaoz_gpu_refusal refusal{};
            khaoz_gpu_handle token = 1;
            CHECK(call(&refusal, [&] {
                      token = khaoz::metal::admit_cocoa_window({.frames_in_flight = 2, .window_admission_only = true},
                                                               lease_for(state));
                  }) == KHAOZ_OK);
            CHECK(token == 0);
            CHECK_FALSE(state.held);

            CHECK(call(&refusal, [&] {
                      khaoz::metal::admit_cocoa_window({.frames_in_flight = 2}, lease_for(state));
                  }) == KHAOZ_ERROR_UNSUPPORTED);
            CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_PRESENTATION_UNAVAILABLE);
            CHECK(refusal.actual_kind == KHAOZ_GPU_WINDOW_COCOA);
            CHECK(refusal.invalid_value == KHAOZ_GPU_BACKEND_METAL);
            CHECK_FALSE(state.held);
            CHECK((state.view.layer == nil));

            CHECK(call(&refusal, [&] {
                      khaoz::metal::admit_cocoa_window({.frames_in_flight = 4, .window_admission_only = true},
                                                       lease_for(state));
                  }) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.reason == KHAOZ_GPU_REASON_INVALID_ARGUMENT);
            CHECK_FALSE(state.held);
        }
    }
}
} // namespace
