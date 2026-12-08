#include "gpu/dispatch.hpp"
#include "gpu/metal/cocoa_frame_drawable.hpp"
#include "gpu_registry_test_access.hpp"
#include "metal_window_fixture.hpp"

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
    bool released_on_main{};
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
                             state.released_on_main = khaoz::metal::on_cocoa_main_thread();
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

    TEST_CASE("CocoaWindowedExportCreatesAndRecreatesADeviceOnTheSameHost") {
        @autoreleasepool {
            static_cast<void>([NSApplication sharedApplication]);
            auto* window = [[NSWindow alloc] initWithContentRect:NSMakeRect(0, 0, 32, 24)
                                                       styleMask:NSWindowStyleMaskBorderless
                                                         backing:NSBackingStoreBuffered
                                                           defer:YES];
            REQUIRE((window != nil));
            window.releasedWhenClosed = NO;
            auto* view = [NSView new];
            window.contentView = view;
            khaoz_gpu_device_windowed_desc request{};
            request.size = sizeof(request);
            request.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
            request.width = 32;
            request.height = 24;
            request.window.size = sizeof(request.window);
            request.window.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
            request.window.kind = KHAOZ_GPU_WINDOW_COCOA;
            request.window.window = std::bit_cast<uintptr_t>((__bridge void*)window);
            request.startup.size = sizeof(request.startup);
            request.startup.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
            request.startup.legacy.size = sizeof(request.startup.legacy);
            request.startup.legacy.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
            request.startup.backend = KHAOZ_GPU_BACKEND_METAL;
            request.startup.frames_in_flight = 2;
            khaoz_gpu_handle previous{};
            for (unsigned attempt = 0; attempt < 2; ++attempt) {
                khaoz_gpu_handle token{};
                REQUIRE(khaoz_gpu_device_create_windowed(&request, &token, nullptr) == KHAOZ_OK);
                CHECK(token != 0);
                CHECK(token != previous);
                CHECK((view.layer != nil));
                khaoz_gpu_presentation_snapshot snapshot{};
                snapshot.size = sizeof(snapshot);
                snapshot.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
                REQUIRE(khaoz_gpu_device_read_presentation(token, &snapshot, nullptr) == KHAOZ_OK);
                CHECK(snapshot.framebuffer != 0);
                CHECK(snapshot.acquisitions == 0);
                REQUIRE(khaoz_gpu_device_destroy(token, nullptr) == KHAOZ_OK);
                CHECK((window.contentView == view));
                CHECK((view.layer == nil));
                CHECK_FALSE(view.wantsLayer);
                previous = token;
            }
            [window close];
        }
    }

    TEST_CASE("CocoaCloseRetriesMandatoryCleanupWithoutReleasingTheLease") {
        @autoreleasepool {
            auto* view = [AttachmentTestView new];
            cocoa_host host{.view = view};
            khaoz_gpu_device_desc settings{};
            const auto open = [&] {
                return khaoz::metal::open_cocoa_frame_device(settings, {.frames_in_flight = 2}, lease_for(host));
            };
            const auto token = open();
            bool registry_failure = false;
            bool device_loss = false;
            bool replacement = false;
            SUBCASE("the view refuses to detach") { view.declinesRollback = YES; }
            SUBCASE("the host replaced the attachment") {
                view.layer = [CALayer layer];
                replacement = true;
            }
            SUBCASE("registry reservation fails before revocation") { registry_failure = true; }
            SUBCASE("a device fault accompanies a detach refusal") {
                device_loss = true;
                view.declinesRollback = YES;
            }
            SUBCASE("an otherwise identical close succeeds") {}
            auto* installed = view.layer;
            if (registry_failure)
                registry_test_access::fail_next_owned_reserve(registry());
            if (device_loss)
                khaoz_test_metal_fault_device(token, 7);
            khaoz_gpu_refusal refusal{};
            const auto close = khaoz_gpu_device_destroy(token, &refusal);
            const bool retry = host.held;
            if (registry_failure || view.declinesRollback) {
                CHECK(close == KHAOZ_ERROR_FAULTED);
                CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE);
                CHECK(refusal.subject == token);
                CHECK(refusal.actual_kind == KHAOZ_GPU_WINDOW_COCOA);
                CHECK(refusal.driver_result == (device_loss ? 7 : 0));
                if (refusal.driver_call != nullptr)
                    CHECK(std::string_view{refusal.driver_call} == (registry_failure ? "detach_device" : "setLayer:"));
                else
                    CHECK(refusal.driver_call != nullptr);
                CHECK(retry);
                if (view.declinesRollback)
                    CHECK((view.layer == installed));
                if (retry) {
                    khaoz_gpu_handle refused{};
                    CHECK(khaoz_gpu_commands_create(token, &refused, nullptr) != KHAOZ_OK);
                    CHECK(refused == 0);
                }
            } else {
                CHECK(close == KHAOZ_OK);
                CHECK_FALSE(retry);
            }
            view.declinesRollback = NO;
            if (retry) {
                const auto closed = khaoz_gpu_device_destroy(token, &refusal);
                CHECK(closed == (device_loss ? KHAOZ_ERROR_FAULTED : KHAOZ_OK));
                if (device_loss)
                    CHECK(refusal.reason == KHAOZ_GPU_REASON_DEVICE_LOST);
            }
            CHECK_FALSE(host.held);
            CHECK(host.released_on_main);
            CHECK((view.layer == (replacement ? installed : nil)));
            if (replacement) {
                view.wantsLayer = NO;
                view.layer = nil;
            }
            const auto recreated = open();
            CHECK(recreated != token);
            CHECK(khaoz_gpu_device_destroy(recreated, nullptr) == KHAOZ_OK);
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

            constexpr auto expected_status = KHAOZ_ERROR_INVALID_ARGUMENT;
            auto expected_reason = KHAOZ_GPU_REASON_INVALID_ARGUMENT;
            std::string_view operation;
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
