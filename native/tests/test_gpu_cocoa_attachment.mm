#include "gpu/dispatch.hpp"
#include "gpu/metal/cocoa_attachment.hpp"

#import <AppKit/AppKit.h>
#import <QuartzCore/CAMetalLayer.h>

#include <doctest/doctest.h>

#include <bit>
#include <string_view>

@interface AttachmentTestView : NSView
@property(nonatomic) BOOL declinesLayer;
@property(nonatomic) BOOL declinesRollback;
@property(nonatomic) BOOL declinesRollbackOnce;
@end

@implementation AttachmentTestView
- (void)setLayer:(CALayer*)layer {
    if (layer == nil ? !self.declinesRollback : !self.declinesLayer)
        [super setLayer:layer];
}

- (void)setWantsLayer:(BOOL)wanted {
    if (!wanted && self.declinesRollbackOnce) {
        self.declinesRollbackOnce = NO;
        return;
    }
    if (wanted || !self.declinesRollback)
        [super setWantsLayer:wanted];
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

    TEST_CASE("CocoaAdmissionRequiresReversibleLayerAttachment") {
        @autoreleasepool {
            auto* view = [AttachmentTestView new];
            cocoa_host state{.view = view};
            khaoz_gpu_refusal refusal{};
            khaoz_gpu_handle token = 1;
            REQUIRE((view.layer == nil));
            REQUIRE_FALSE(view.wantsLayer);
            bool refused_once = false;
            SUBCASE("restore the view before returning the lease") {}
            SUBCASE("the view refuses to restore its backing state") { view.declinesRollback = YES; }
            SUBCASE("teardown keeps a refused restore as reported") {
                view.declinesRollbackOnce = YES;
                refused_once = true;
            }
            const auto status = call(&refusal, [&] {
                token = khaoz::metal::admit_cocoa_window({.frames_in_flight = 2, .window_admission_only = true},
                                                         lease_for(state));
            });
            CHECK_FALSE(state.held);
            if (refused_once) {
                CHECK(status == KHAOZ_ERROR_UNSUPPORTED);
                CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_COCOA_LAYER_UNAVAILABLE);
                REQUIRE(refusal.driver_call != nullptr);
                CHECK(std::string_view{refusal.driver_call} == "setWantsLayer:");
                CHECK(token == 1);
                CHECK(state.released_with_wants_layer);
                view.wantsLayer = NO;
            } else if (view.declinesRollback) {
                CHECK(status == KHAOZ_ERROR_UNSUPPORTED);
                CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_COCOA_LAYER_UNAVAILABLE);
                CHECK(refusal.actual_kind == KHAOZ_GPU_WINDOW_COCOA);
                CHECK(refusal.invalid_value == KHAOZ_GPU_BACKEND_METAL);
                REQUIRE(refusal.driver_call != nullptr);
                CHECK(std::string_view{refusal.driver_call} == "setLayer:");
                CHECK(token == 1);
                CHECK((state.released_with_layer != nil));
                CHECK(state.released_with_wants_layer);
                view.declinesRollback = NO;
                view.wantsLayer = NO;
                view.layer = nil;
            } else {
                CHECK(status == KHAOZ_OK);
                CHECK(token == 0);
                CHECK((state.released_with_layer == nil));
                CHECK_FALSE(state.released_with_wants_layer);
            }
        }
    }

    TEST_CASE("CocoaWindowedExportAdmitsLiveWindowsAndReportsTypedRefusals") {
        @autoreleasepool {
            static_cast<void>([NSApplication sharedApplication]);
            auto* window = [[NSWindow alloc] initWithContentRect:NSMakeRect(0, 0, 320, 200)
                                                       styleMask:NSWindowStyleMaskBorderless
                                                         backing:NSBackingStoreBuffered
                                                           defer:YES];
            REQUIRE((window != nil));
            window.releasedWhenClosed = NO;
            auto* view = [NSView new];
            window.contentView = view;
            REQUIRE((window.contentView == view));
            REQUIRE((view.layer == nil));
            REQUIRE_FALSE(view.wantsLayer);

            khaoz_gpu_device_windowed_desc request{};
            request.size = sizeof(request);
            request.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
            request.width = 320;
            request.height = 200;
            request.flags = KHAOZ_GPU_WINDOW_ADMISSION_ONLY;
            request.window.size = sizeof(request.window);
            request.window.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
            request.window.kind = KHAOZ_GPU_WINDOW_COCOA;
            request.window.window = std::bit_cast<uintptr_t>((__bridge void*)window);
            request.startup.size = sizeof(request.startup);
            request.startup.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
            request.startup.legacy.size = sizeof(request.startup.legacy);
            request.startup.legacy.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
            request.startup.backend = KHAOZ_GPU_BACKEND_METAL;
            khaoz_gpu_refusal refusal{};
            khaoz_gpu_handle token = 1;
            CHECK(khaoz_gpu_device_create_windowed(&request, &token, &refusal) == KHAOZ_OK);
            CHECK(token == 0);
            CHECK((window.contentView == view));
            CHECK((view.layer == nil));
            CHECK_FALSE(view.wantsLayer);

            auto expected_status = KHAOZ_ERROR_INVALID_ARGUMENT;
            auto expected_reason = KHAOZ_GPU_REASON_INVALID_ARGUMENT;
            std::string_view operation;
            SUBCASE("ordinary creation still refuses presentation") {
                request.flags = 0;
                expected_status = KHAOZ_ERROR_UNSUPPORTED;
                expected_reason = KHAOZ_GPU_REASON_WINDOW_PRESENTATION_UNAVAILABLE;
            }
            SUBCASE("a live object of the wrong class is an invalid handle") {
                request.window.window = std::bit_cast<uintptr_t>((__bridge void*)view);
                expected_reason = KHAOZ_GPU_REASON_WINDOW_HANDLES;
            }
            SUBCASE("a window without a content view identifies the missing property") {
                window.contentView = nil;
                REQUIRE((window.contentView == nil));
                expected_reason = KHAOZ_GPU_REASON_WINDOW_COCOA_VIEW_MISSING;
                operation = "contentView";
            }
            SUBCASE("four frames in flight exceed the Cocoa drawable pool") { request.startup.frames_in_flight = 4; }
            token = 1;
            CHECK(khaoz_gpu_device_create_windowed(&request, &token, &refusal) == expected_status);
            CHECK(token == 0);
            CHECK(refusal.reason == expected_reason);
            CHECK(refusal.actual_kind == KHAOZ_GPU_WINDOW_COCOA);
            CHECK(refusal.invalid_value == KHAOZ_GPU_BACKEND_METAL);
            if (!operation.empty()) {
                REQUIRE(refusal.driver_call != nullptr);
                CHECK(std::string_view{refusal.driver_call} == operation);
            }
            CHECK((view.layer == nil));
            CHECK_FALSE(view.wantsLayer);
            [window close];
        }
    }
}
} // namespace
