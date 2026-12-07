#include "metal_window_fixture.hpp"

#import <AppKit/AppKit.h>
#import <QuartzCore/CAMetalLayer.h>

#include <doctest/doctest.h>

#include <bit>

@interface UnavailableMetalLayer : CAMetalLayer
@property(nonatomic) BOOL unavailable;
@property(nonatomic) uint64_t gpuOwner;
@property(nonatomic) uint64_t observedFramebuffer;
@property(nonatomic) uint32_t queueIdle;
@end

@implementation UnavailableMetalLayer
- (id<CAMetalDrawable>)nextDrawable {
    if (!self.unavailable)
        return [super nextDrawable];
    khaoz_gpu_presentation_snapshot snapshot{};
    snapshot.size = sizeof(snapshot);
    snapshot.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    if (khaoz_gpu_device_read_presentation(self.gpuOwner, &snapshot, nullptr) == KHAOZ_OK)
        self.observedFramebuffer = snapshot.framebuffer;
    uint32_t idle{};
    if (khaoz_gpu_device_wait(self.gpuOwner, 0, &idle, nullptr) == KHAOZ_OK)
        self.queueIdle = idle;
    return nil;
}
@end

namespace {

khaoz_gpu_device_windowed_desc window_request(CAMetalLayer* layer) {
    khaoz_gpu_device_windowed_desc request{};
    request.size = sizeof(request);
    request.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    request.width = 32;
    request.height = 24;
    request.flags = KHAOZ_GPU_WINDOW_DRAWABLE_AVAILABLE | KHAOZ_GPU_WINDOW_VSYNC;
    request.window.size = sizeof(request.window);
    request.window.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    request.window.kind = KHAOZ_GPU_WINDOW_COCOA;
    request.window.window = std::bit_cast<uintptr_t>((__bridge void*)layer);
    request.startup.size = sizeof(request.startup);
    request.startup.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    request.startup.legacy.size = sizeof(request.startup.legacy);
    request.startup.legacy.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    request.startup.backend = KHAOZ_GPU_BACKEND_METAL;
    request.startup.frames_in_flight = 2;
    return request;
}

struct window_device {
    khaoz_gpu_handle owner{};
    ~window_device() {
        if (owner != 0)
            CHECK(khaoz_gpu_device_destroy(owner, nullptr) == KHAOZ_OK);
    }
};

khaoz_gpu_presentation_snapshot read_frame(khaoz_gpu_handle owner) {
    khaoz_gpu_presentation_snapshot snapshot{};
    snapshot.size = sizeof(snapshot);
    snapshot.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    REQUIRE(khaoz_gpu_device_read_presentation(owner, &snapshot, nullptr) == KHAOZ_OK);
    return snapshot;
}

TEST_SUITE("GpuMetalWindowFrames") {
    TEST_CASE("MetalCocoaFrameConfiguresAndReturnsTheOwnedView") {
        @autoreleasepool {
            static_cast<void>([NSApplication sharedApplication]);
            auto* host = [[NSWindow alloc] initWithContentRect:NSMakeRect(0, 0, 32, 24)
                                                     styleMask:NSWindowStyleMaskBorderless
                                                       backing:NSBackingStoreBuffered
                                                         defer:YES];
            REQUIRE((host != nil));
            host.releasedWhenClosed = NO;
            auto* view = [NSView new];
            host.contentView = view;
            auto request = window_request(nil);
            request.window.window = std::bit_cast<uintptr_t>((__bridge void*)host);
            request.flags = KHAOZ_GPU_WINDOW_VSYNC;
            {
                window_device window;
                REQUIRE(khaoz_test_open_metal_window(&request, &window.owner, nullptr) == KHAOZ_OK);
                REQUIRE([view.layer isKindOfClass:[CAMetalLayer class]]);
                auto* layer = (CAMetalLayer*)view.layer;
                CHECK((layer.device != nil));
                CHECK(layer.framebufferOnly);
                CHECK(layer.allowsNextDrawableTimeout);
                CHECK(layer.displaySyncEnabled);
                CHECK(layer.maximumDrawableCount == 2);
                CHECK(layer.drawableSize.width == 32);
                CHECK(layer.drawableSize.height == 24);
                const auto frame = read_frame(window.owner);
                REQUIRE(frame.framebuffer != 0);
                CHECK(frame.acquisitions == 0);

                khaoz_gpu_refusal refusal{};
                CHECK(khaoz_gpu_resource_destroy(window.owner, frame.framebuffer, &refusal) ==
                      KHAOZ_ERROR_INVALID_ARGUMENT);
                CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_FRAMEBUFFER_OWNED);
                CHECK(refusal.subject == frame.framebuffer);
                CHECK(read_frame(window.owner).framebuffer == frame.framebuffer);
            }
            CHECK((host.contentView == view));
            CHECK((view.layer == nil));
            CHECK_FALSE(view.wantsLayer);
            [host close];
        }
    }

    TEST_CASE("MetalNilDrawableRefusesTheWriteAndLeavesTheRecordingRetryable") {
        @autoreleasepool {
            auto* layer = [UnavailableMetalLayer layer];
            layer.unavailable = YES;
            const auto request = window_request(layer);
            window_device window;
            REQUIRE(khaoz_test_open_metal_layer(&request, &window.owner, nullptr) == KHAOZ_OK);
            const auto initial = read_frame(window.owner);
            layer.gpuOwner = window.owner;

            khaoz_gpu_handle list{};
            REQUIRE(khaoz_gpu_commands_create(window.owner, &list, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_commands_begin(window.owner, list, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_commands_set_framebuffer(window.owner, list, initial.framebuffer, nullptr, nullptr) ==
                    KHAOZ_OK);
            const khaoz_gpu_color_clear_desc clear{sizeof(clear), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 1, 0, 1, 1};
            khaoz_gpu_refusal refusal{};
            CHECK(khaoz_gpu_commands_clear_color(window.owner, list, &clear, &refusal) == KHAOZ_ERROR_UNSUPPORTED);
            CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_FRAME_UNAVAILABLE);
            CHECK(refusal.subject == initial.framebuffer);
            CHECK(layer.observedFramebuffer == initial.framebuffer);
            CHECK(layer.queueIdle == 1);
            CHECK(read_frame(window.owner).acquisitions == 0);

            layer.unavailable = NO;
            REQUIRE(khaoz_gpu_commands_clear_color(window.owner, list, &clear, nullptr) == KHAOZ_OK);
            CHECK(read_frame(window.owner).acquisitions == 1);
            REQUIRE(khaoz_gpu_commands_end(window.owner, list, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_submit(window.owner, list, nullptr, 0, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
        }
    }

    TEST_CASE("MetalPresentationBindingDefersAcquisitionUntilAWrite") {
        @autoreleasepool {
            auto* layer = [CAMetalLayer layer];
            const auto request = window_request(layer);
            window_device window;
            REQUIRE(khaoz_test_open_metal_layer(&request, &window.owner, nullptr) == KHAOZ_OK);
            const auto initial = read_frame(window.owner);
            REQUIRE(initial.framebuffer != 0);
            CHECK(initial.width == 32);
            CHECK(initial.height == 24);
            CHECK(initial.acquisitions == 0);
            REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);

            khaoz_gpu_handle list{};
            REQUIRE(khaoz_gpu_commands_create(window.owner, &list, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_commands_begin(window.owner, list, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_commands_set_framebuffer(window.owner, list, initial.framebuffer, nullptr, nullptr) ==
                    KHAOZ_OK);
            CHECK(read_frame(window.owner).acquisitions == 0);
            const khaoz_gpu_color_clear_desc clear{sizeof(clear), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 1, 0, 1, 1};
            REQUIRE(khaoz_gpu_commands_clear_color(window.owner, list, &clear, nullptr) == KHAOZ_OK);
            CHECK(read_frame(window.owner).acquisitions == 1);
            REQUIRE(khaoz_gpu_commands_end(window.owner, list, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_submit(window.owner, list, nullptr, 0, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
            const auto after = read_frame(window.owner);
            CHECK(after.framebuffer == initial.framebuffer);
            CHECK(after.acquisitions == 1);
            CHECK(after.image_submissions == 1);
            CHECK(after.presents == 1);
        }
    }
}
} // namespace
