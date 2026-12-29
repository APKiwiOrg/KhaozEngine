#include "gpu_framebuffer_fixture.hpp"
#include "gpu_metal_fixture.hpp"
#include "gpu_window_close.hpp"
#include "metal_window_fixture.hpp"
#include "gpu/metal/cocoa_frame_drawable.hpp"
#include "gpu/presentation/windowed_api.hpp"

#import <AppKit/AppKit.h>
#import <Metal/Metal.h>
#import <QuartzCore/CAMetalLayer.h>
#import <objc/runtime.h>

#include <doctest/doctest.h>

#include <array>
#include <bit>
#include <chrono>
#include <cstring>
#include <future>
#include <latch>
#include <memory>
#include <string_view>
#include <thread>
#include <vector>

@interface UnavailableMetalLayer : CAMetalLayer
@property(nonatomic) BOOL unavailable;
@property(nonatomic, copy) void (^beforeAcquire)();
@property(nonatomic, copy) void (^afterResize)();
@property(nonatomic) BOOL queriedReceiptClass;
@property(nonatomic) uint32_t acquireCalls;
@property(nonatomic) CGSize textureSize;
@property(nonatomic) uint64_t gpuOwner;
@property(nonatomic) uint64_t observedFramebuffer;
@property(nonatomic) uint32_t queueIdle;
@property(nonatomic) khaoz_status destroyStatus;
@property(nonatomic) uint32_t destroyReason;
@property(nonatomic) uint64_t destroySubject;
@end

@implementation UnavailableMetalLayer
- (void)setDrawableSize:(CGSize)size {
    [super setDrawableSize:size];
    if (auto callback = self.afterResize)
        callback();
}

- (id<CAMetalDrawable>)nextDrawable {
    self.acquireCalls += 1;
    if (auto callback = self.beforeAcquire)
        callback();
    if (!self.unavailable) {
        auto drawable = [super nextDrawable];
        if (drawable != nil)
            self.textureSize =
                CGSizeMake(static_cast<CGFloat>(drawable.texture.width), static_cast<CGFloat>(drawable.texture.height));
        return drawable;
    }
    if (self.gpuOwner == 0)
        return nil;
    khaoz_gpu_presentation_snapshot snapshot{};
    snapshot.size = sizeof(snapshot);
    snapshot.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    if (khaoz_gpu_device_read_presentation(self.gpuOwner, &snapshot, nullptr) == KHAOZ_OK)
        self.observedFramebuffer = snapshot.framebuffer;
    uint32_t idle{};
    if (khaoz_gpu_device_wait(self.gpuOwner, 0, &idle, nullptr) == KHAOZ_OK)
        self.queueIdle = idle;
    khaoz_gpu_refusal refusal{};
    self.destroyStatus = khaoz_gpu_device_destroy(self.gpuOwner, &refusal);
    self.destroyReason = refusal.reason;
    self.destroySubject = refusal.subject;
    return nil;
}

- (BOOL)isKindOfClass:(Class)expected {
    if (expected == objc_lookUpClass("MetalReceiptLayer"))
        self.queriedReceiptClass = YES;
    return [super isKindOfClass:expected];
}
@end

@interface MetricsWindow : NSWindow
@property(nonatomic) CGFloat testScale;
@property(nonatomic) BOOL drawableVisible;
@property(nonatomic) NSInteger testTimeMilliseconds;
@property(nonatomic, copy) void (^beforeScaleQuery)();
@end

@implementation MetricsWindow
- (CGFloat)backingScaleFactor {
    if (auto callback = self.beforeScaleQuery)
        callback();
    return self.testScale > 0 ? self.testScale : 1;
}
- (BOOL)isVisible {
    return self.drawableVisible;
}
- (NSWindowOcclusionState)occlusionState {
    return self.drawableVisible ? NSWindowOcclusionStateVisible : 0;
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

khaoz_gpu_device_windowed_desc attached_request(NSWindow* host, bool available) {
    auto request = window_request(nil);
    request.window.window = std::bit_cast<uintptr_t>((__bridge void*)host);
    if (!available)
        request.flags &= ~static_cast<uint32_t>(KHAOZ_GPU_WINDOW_DRAWABLE_AVAILABLE);
    return request;
}

MetricsWindow* observed_window(bool visible) {
    static_cast<void>([NSApplication sharedApplication]);
    auto* host = [[MetricsWindow alloc] initWithContentRect:NSMakeRect(0, 0, 32, 24)
                                                  styleMask:NSWindowStyleMaskBorderless
                                                    backing:NSBackingStoreBuffered
                                                      defer:YES];
    REQUIRE((host != nil));
    host.releasedWhenClosed = NO;
    host.drawableVisible = visible;
    host.contentView.layer = [UnavailableMetalLayer layer];
    host.contentView.wantsLayer = YES;
    return host;
}

struct window_device {
    khaoz_gpu_handle owner{};
    ~window_device() {
        if (owner != 0)
            CHECK(khaoz::gpu::test::close_window_device(owner) == KHAOZ_OK);
    }
};

khaoz_gpu_presentation_snapshot read_frame(khaoz_gpu_handle owner) {
    khaoz_gpu_presentation_snapshot snapshot{};
    snapshot.size = sizeof(snapshot);
    snapshot.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    REQUIRE(khaoz_gpu_device_read_presentation(owner, &snapshot, nullptr) == KHAOZ_OK);
    return snapshot;
}

khaoz_gpu_handle begin_list(khaoz_gpu_handle owner) {
    khaoz_gpu_handle list{};
    REQUIRE(khaoz_gpu_commands_create(owner, &list, nullptr) == KHAOZ_OK);
    REQUIRE(khaoz_gpu_commands_begin(owner, list, nullptr) == KHAOZ_OK);
    return list;
}

khaoz_gpu_handle begin_frame(khaoz_gpu_handle owner, khaoz_gpu_handle framebuffer) {
    const auto list = begin_list(owner);
    REQUIRE(khaoz_gpu_commands_set_framebuffer(owner, list, framebuffer, nullptr, nullptr) == KHAOZ_OK);
    return list;
}

khaoz_gpu_handle vertex_stream_pipeline(khaoz_gpu_handle owner, const khaoz_gpu_presentation_snapshot& frame) {
    using khaoz::gpu::test::record;
    constexpr std::string_view source = R"(
#include <metal_stdlib>
using namespace metal;
struct scaled_vertex { float scale [[attribute(0)]]; };
vertex float4 triangle(scaled_vertex input [[stage_in]], uint id [[vertex_id]]) {
    const float2 corners[] = { float2(-1, -1), float2(3, -1), float2(-1, 3) };
    return float4(corners[id] * input.scale, 0, 1);
}
fragment float4 shade() { return float4(1, 0, 0, 1); }
)";
    const auto stage = [&](khaoz_gpu_shader_stage kind, std::string_view entry) {
        auto payload = record<khaoz_gpu_shader_payload>();
        payload.stage = kind;
        payload.kind = KHAOZ_GPU_SHADER_PAYLOAD_MSL;
        payload.bytes = source.data();
        payload.byte_count = static_cast<uint32_t>(source.size());
        payload.entry_point = entry.data();
        payload.entry_point_bytes = static_cast<uint32_t>(entry.size());
        return payload;
    };
    const auto vertex = stage(KHAOZ_GPU_SHADER_VERTEX, "triangle");
    const auto fragment = stage(KHAOZ_GPU_SHADER_FRAGMENT, "shade");
    auto stages = record<khaoz_gpu_graphics_program_desc>();
    stages.vertex = &vertex;
    stages.fragment = &fragment;
    auto color = record<khaoz_gpu_pipeline_attachment>();
    color.format = frame.format;
    auto stream = record<khaoz_gpu_vertex_binding>();
    stream.stride = sizeof(float);
    auto attribute = record<khaoz_gpu_vertex_attribute>();
    attribute.format = KHAOZ_GPU_VERTEX_FORMAT_FLOAT1;
    auto desc = record<khaoz_gpu_graphics_pipeline_desc>();
    REQUIRE(khaoz_gpu_graphics_program_create(owner, &stages, &desc.program, nullptr) == KHAOZ_OK);
    desc.colors = &color;
    desc.color_count = desc.sample_count = desc.depth_clip = 1;
    desc.cull = KHAOZ_GPU_CULL_NONE;
    desc.vertex_bindings = &stream;
    desc.vertex_attributes = &attribute;
    desc.vertex_binding_count = desc.vertex_attribute_count = 1;
    khaoz_gpu_handle pipeline{};
    REQUIRE(khaoz_gpu_graphics_pipeline_create(owner, &desc, &pipeline, nullptr) == KHAOZ_OK);
    return pipeline;
}

struct uniform_readback {
    khaoz_gpu_handle owner;
    khaoz_gpu_handle uniform{};
    khaoz_gpu_handle staging{};

    uniform_readback(const window_device& window, uint32_t initial) : owner(window.owner) {
        const khaoz_gpu_buffer_desc source{sizeof(source), KHAOZ_GPU_DESCRIPTOR_VERSION, sizeof(initial),
                                           KHAOZ_GPU_BUFFER_UNIFORM};
        const khaoz_gpu_buffer_desc target{sizeof(target), KHAOZ_GPU_DESCRIPTOR_VERSION, 2 * sizeof(initial),
                                           KHAOZ_GPU_BUFFER_STAGING};
        REQUIRE(khaoz_gpu_buffer_create(owner, &source, &uniform, nullptr) == KHAOZ_OK);
        REQUIRE(khaoz_gpu_buffer_create(owner, &target, &staging, nullptr) == KHAOZ_OK);
        REQUIRE(khaoz_gpu_buffer_update(owner, uniform, 0, &initial, sizeof(initial), nullptr) == KHAOZ_OK);
    }

    void record(khaoz_gpu_handle list, uint32_t index) const {
        REQUIRE(khaoz_gpu_commands_copy_buffer(owner, list, uniform, 0, staging, index * sizeof(uint32_t),
                                               sizeof(uint32_t), nullptr) == KHAOZ_OK);
    }

    std::array<uint32_t, 2> read() const {
        void* mapped{};
        REQUIRE(khaoz_gpu_buffer_map(owner, staging, KHAOZ_GPU_MAP_READ, &mapped, nullptr) == KHAOZ_OK);
        std::array<uint32_t, 2> result{};
        std::memcpy(result.data(), mapped, sizeof(result));
        REQUIRE(khaoz_gpu_buffer_unmap(owner, staging, nullptr) == KHAOZ_OK);
        return result;
    }
};

void require_owner_close(window_device& window) {
    const auto owner = window.owner;
    REQUIRE(khaoz::gpu::test::close_window_device(owner) == KHAOZ_OK);
    window.owner = 0;
    khaoz_gpu_presentation_snapshot snapshot{};
    snapshot.size = sizeof(snapshot);
    snapshot.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    khaoz_gpu_refusal refusal{};
    CHECK(khaoz_gpu_device_read_presentation(owner, &snapshot, &refusal) == KHAOZ_ERROR_STALE_HANDLE);
    CHECK(refusal.reason == KHAOZ_GPU_REASON_STALE);
}

void request_extent(khaoz_gpu_handle owner, std::array<uint32_t, 2> extent) {
    const auto [width, height] = extent;
    const khaoz_gpu_presentation_config config{
        sizeof(config), KHAOZ_GPU_DESCRIPTOR_VERSION, KHAOZ_GPU_PRESENTATION_FIELD_EXTENT, width, height, 0, 0};
    REQUIRE(khaoz_gpu_device_configure_presentation(owner, &config, nullptr) == KHAOZ_OK);
}

void clear_and_submit(khaoz_gpu_handle owner, khaoz_gpu_handle framebuffer) {
    const auto list = begin_frame(owner, framebuffer);
    const khaoz_gpu_color_clear_desc clear{sizeof(clear), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 1, 0, 1, 1};
    REQUIRE(khaoz_gpu_commands_clear_color(owner, list, &clear, nullptr) == KHAOZ_OK);
    REQUIRE(khaoz_gpu_commands_end(owner, list, nullptr) == KHAOZ_OK);
    REQUIRE(khaoz_gpu_submit(owner, list, nullptr, 0, nullptr) == KHAOZ_OK);
}

void notify(NSWindow* window, NSNotificationName name) {
    [[NSNotificationCenter defaultCenter] postNotificationName:name object:window];
}

void during_next_acquire(MetricsWindow* host, void (^action)(MetricsWindow*)) {
    __weak MetricsWindow* weak_host = host;
    __weak UnavailableMetalLayer* weak_layer = (UnavailableMetalLayer*)host.contentView.layer;
    weak_layer.beforeAcquire = ^{
      weak_layer.beforeAcquire = nil;
      action(weak_host);
    };
}

void during_metrics_sample(MetricsWindow* host, void (^action)(MetricsWindow*)) {
    __weak MetricsWindow* weak_host = host;
    host.beforeScaleQuery = ^{
      weak_host.beforeScaleQuery = nil;
      action(weak_host);
    };
    notify(host, NSWindowDidChangeOcclusionStateNotification);
}

struct fullscreen_frames {
    MetricsWindow* host = observed_window(true);
    UnavailableMetalLayer* layer = (UnavailableMetalLayer*)host.contentView.layer;
    window_device window;

    fullscreen_frames() {
        const auto request = attached_request(host, true);
        REQUIRE(khaoz::gpu::create_windowed_device(
                    &request, &window.owner, nullptr,
                    [](const khaoz_gpu_device_windowed_desc& desc, khaoz::gpu::device_open_options options,
                       std::unique_ptr<khaoz::gpu::window_lease> lease) {
                        khaoz::metal::cocoa_frame_policy policy;
                        policy.metrics_clock.read = [](void* context) noexcept {
                            auto* window = (__bridge MetricsWindow*)context;
                            return std::chrono::steady_clock::time_point{
                                std::chrono::milliseconds{window.testTimeMilliseconds}};
                        };
                        policy.metrics_clock.context = std::bit_cast<void*>(static_cast<uintptr_t>(desc.window.window));
                        return khaoz::metal::open_cocoa_frame_device(desc.startup.legacy, options, std::move(lease),
                                                                    policy);
                    }) == KHAOZ_OK);
    }

    ~fullscreen_frames() {
        if (window.owner != 0) {
            CHECK(khaoz_gpu_device_destroy(window.owner, nullptr) == KHAOZ_OK);
            window.owner = 0;
        }
        [host close];
    }

    void signal(NSNotificationName name) { notify(host, name); }
    void start() { signal(NSWindowWillEnterFullScreenNotification); }
    void advance(std::chrono::milliseconds elapsed) { host.testTimeMilliseconds += elapsed.count(); }
    void boundary() { REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK); }
    void render() { clear_and_submit(window.owner, read_frame(window.owner).framebuffer); }

    void orphan_frame() {
        const auto calls = layer.acquireCalls;
        const auto presents = read_frame(window.owner).presents;
        render();
        boundary();
        REQUIRE(layer.acquireCalls == calls);
        CHECK(read_frame(window.owner).presents == presents);
    }

    void presented_frame() {
        const auto presents = read_frame(window.owner).presents;
        render();
        boundary();
        REQUIRE(read_frame(window.owner).presents == presents + 1);
    }
};

struct writer_attempt {
    khaoz_gpu_handle list{};
    khaoz_status status{};
    khaoz_gpu_refusal refusal{};
};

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
            request.width = request.height = 1;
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
                const auto backing = [view convertSizeToBacking:view.bounds.size];
                CHECK(layer.drawableSize.width == backing.width);
                CHECK(layer.drawableSize.height == backing.height);
                const auto frame = read_frame(window.owner);
                CHECK(frame.width == static_cast<uint32_t>(backing.width));
                CHECK(frame.height == static_cast<uint32_t>(backing.height));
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

    TEST_CASE("MetalNilDrawableRendersAnOrphanAndRecoversTheNextFrame") {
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
            REQUIRE(khaoz_gpu_commands_clear_color(window.owner, list, &clear, nullptr) == KHAOZ_OK);
            CHECK(layer.observedFramebuffer == initial.framebuffer);
            CHECK(layer.queueIdle == 1);
            CHECK(layer.destroyStatus == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(layer.destroyReason == KHAOZ_GPU_REASON_WINDOW_QUEUE_BUSY);
            CHECK(layer.destroySubject == window.owner);
            CHECK(layer.acquireCalls == 1);
            CHECK(read_frame(window.owner).acquisitions == 0);

            constexpr uint32_t row_pitch = 256;
            const khaoz_gpu_buffer_desc staging{sizeof(staging), KHAOZ_GPU_DESCRIPTOR_VERSION,
                                                row_pitch * initial.height, KHAOZ_GPU_BUFFER_STAGING};
            khaoz_gpu_handle readback{};
            REQUIRE(khaoz_gpu_buffer_create(window.owner, &staging, &readback, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_test_metal_copy_drawable(window.owner, list, readback, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_commands_end(window.owner, list, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_submit(window.owner, list, nullptr, 0, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
            CHECK(read_frame(window.owner).presents == 0);

            uint32_t idle{};
            REQUIRE(khaoz_gpu_device_wait(window.owner, UINT64_MAX, &idle, nullptr) == KHAOZ_OK);
            REQUIRE(idle == 1);
            void* mapped{};
            REQUIRE(khaoz_gpu_buffer_map(window.owner, readback, KHAOZ_GPU_MAP_READ, &mapped, nullptr) == KHAOZ_OK);
            const auto* bytes = static_cast<const uint8_t*>(mapped);
            constexpr std::array<uint8_t, 4> magenta{255, 0, 255, 255};
            const auto corner = row_pitch * (initial.height - 1) + 4 * (initial.width - 1);
            CHECK(std::memcmp(bytes + corner, magenta.data(), magenta.size()) == 0);
            REQUIRE(khaoz_gpu_buffer_unmap(window.owner, readback, nullptr) == KHAOZ_OK);

            layer.unavailable = NO;
            clear_and_submit(window.owner, initial.framebuffer);
            CHECK(read_frame(window.owner).acquisitions == 1);
            CHECK(layer.acquireCalls == 2);
            REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
            CHECK(read_frame(window.owner).presents == 1);
            REQUIRE(khaoz::gpu::test::close_window_device(window.owner) == KHAOZ_OK);
            window.owner = 0;
        }
    }

    TEST_CASE("MetalCocoaNonzeroHiddenExtentRendersAndSameSizeRestoreAcquires") {
        @autoreleasepool {
            auto* host = observed_window(false);
            auto* layer = (UnavailableMetalLayer*)host.contentView.layer;
            const auto request = attached_request(host, false);
            {
                window_device window;
                REQUIRE(khaoz_test_open_metal_window(&request, &window.owner, nullptr) == KHAOZ_OK);
                const auto hidden = read_frame(window.owner);
                REQUIRE(hidden.width == 32);
                REQUIRE(hidden.height == 24);
                clear_and_submit(window.owner, hidden.framebuffer);
                REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
                CHECK(layer.acquireCalls == 0);
                CHECK(read_frame(window.owner).presents == 0);

                host.drawableVisible = YES;
                notify(host, NSWindowDidDeminiaturizeNotification);
                REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
                const auto restored = read_frame(window.owner);
                CHECK(restored.width == hidden.width);
                CHECK(restored.height == hidden.height);
                CHECK(restored.framebuffer == hidden.framebuffer);
                clear_and_submit(window.owner, restored.framebuffer);
                CHECK(read_frame(window.owner).acquisitions == 1);
                CHECK(layer.textureSize.width == 32);
                CHECK(layer.textureSize.height == 24);
                REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
            }
            [host close];
        }
    }

    TEST_CASE("MetalCocoaFullScreenEntrySkipsDrawablesUntilTheHostRecovers" *
              doctest::description("Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2400")) {
        using namespace std::chrono_literals;
        @autoreleasepool {
            fullscreen_frames frames;
            const struct {
                const char* label;
                NSNotificationName notification;
            } completions[] = {
                {"Did enter", NSWindowDidEnterFullScreenNotification},
                {"Will exit", NSWindowWillExitFullScreenNotification},
                {"Did exit", NSWindowDidExitFullScreenNotification},
                {"Did fail to enter", @"NSWindowDidFailToEnterFullScreenNotification"},
            };
            for (const auto& row : completions) {
                SUBCASE(row.label) {
                    frames.start();
                    frames.orphan_frame();
                    frames.signal(row.notification);
                    frames.boundary();
                    frames.presented_frame();
                }
            }
            SUBCASE("A missed completion expires in the render and present loop") {
                frames.start();
                frames.advance(1999ms);
                frames.orphan_frame();
                frames.advance(1ms);
                frames.orphan_frame();
                frames.presented_frame();
            }
            SUBCASE("A backing change is applied while entering and the end refreshes geometry") {
                frames.start();
                frames.host.testScale = 2;
                frames.signal(NSWindowDidChangeBackingPropertiesNotification);
                frames.orphan_frame();
                REQUIRE(frames.layer.contentsScale == 2);
                frames.host.testScale = 3;
                request_extent(frames.window.owner, {48, 36});
                frames.signal(NSWindowDidEnterFullScreenNotification);
                frames.boundary();
                CHECK(frames.layer.contentsScale == 3);
                frames.presented_frame();
                CHECK(frames.layer.textureSize.width == 48);
                CHECK(frames.layer.textureSize.height == 36);
            }
            SUBCASE("The start can arrive inside a metrics sample") {
                during_metrics_sample(frames.host, ^(MetricsWindow* sampling) {
                  notify(sampling, NSWindowWillEnterFullScreenNotification);
                });
                frames.orphan_frame();
            }
            SUBCASE("The end can arrive inside a metrics sample") {
                frames.start();
                frames.orphan_frame();
                during_metrics_sample(frames.host, ^(MetricsWindow* sampling) {
                  notify(sampling, NSWindowDidEnterFullScreenNotification);
                });
                frames.boundary();
                frames.presented_frame();
            }
            SUBCASE("The next entry starts a new budget") {
                frames.start();
                frames.orphan_frame();
                frames.advance(1500ms);
                frames.signal(NSWindowDidEnterFullScreenNotification);
                frames.boundary();
                frames.start();
                frames.advance(500ms);
                frames.orphan_frame();
                frames.advance(1500ms);
                frames.orphan_frame();
                frames.presented_frame();
            }
            SUBCASE("A repeated start moves the deadline") {
                frames.start();
                frames.advance(1500ms);
                frames.start();
                frames.advance(500ms);
                frames.orphan_frame();
                frames.advance(1500ms);
                frames.orphan_frame();
                frames.presented_frame();
            }
            SUBCASE("Leaving full screen still presents") {
                frames.signal(NSWindowWillExitFullScreenNotification);
                frames.presented_frame();
                frames.signal(NSWindowDidExitFullScreenNotification);
                frames.presented_frame();
            }
            SUBCASE("Close returns the lease before the entry ends") {
                frames.start();
                frames.render();
                REQUIRE(frames.layer.acquireCalls == 0);
                require_owner_close(frames.window);
            }
        }
    }

    TEST_CASE("MetalCocoaBackingScaleChangeRenewsTheDrawableAndKeepsTheExtent") {
        @autoreleasepool {
            auto* host = observed_window(true);
            auto* layer = (UnavailableMetalLayer*)host.contentView.layer;
            const auto request = attached_request(host, true);
            {
                window_device window;
                REQUIRE(khaoz_test_open_metal_window(&request, &window.owner, nullptr) == KHAOZ_OK);
                const auto old = read_frame(window.owner);
                std::array<uint32_t, 2> extent{old.width, old.height};
                bool pending_request{};
                SUBCASE("The open-time extent stays") {}
                SUBCASE("A pending pixel request still applies") {
                    pending_request = true;
                    extent = {40, 28};
                    request_extent(window.owner, extent);
                }
                CHECK(layer.contentsScale == 1);
                during_next_acquire(host, ^(MetricsWindow* current) {
                  current.testScale = 2;
                  notify(current, NSWindowDidChangeBackingPropertiesNotification);
                });
                clear_and_submit(window.owner, old.framebuffer);
                CHECK(read_frame(window.owner).acquisitions == 0);
                REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
                const auto scaled = read_frame(window.owner);
                CHECK(scaled.framebuffer == old.framebuffer);
                CHECK(scaled.presents == 0);
                CHECK((scaled.generation > old.generation) == pending_request);
                CHECK(scaled.width == extent[0]);
                CHECK(scaled.height == extent[1]);
                CHECK(layer.contentsScale == 2);
                CHECK(layer.drawableSize.width == extent[0]);
                CHECK(layer.drawableSize.height == extent[1]);
                clear_and_submit(window.owner, scaled.framebuffer);
                CHECK(read_frame(window.owner).acquisitions == 1);
                CHECK(layer.textureSize.width == extent[0]);
                CHECK(layer.textureSize.height == extent[1]);

                request_extent(window.owner, {64, 48});
                REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
                const auto resized = read_frame(window.owner);
                CHECK(resized.presents == 1);
                CHECK(resized.generation > scaled.generation);
                CHECK(resized.width == 64);
                CHECK(resized.height == 48);
                clear_and_submit(window.owner, resized.framebuffer);
                CHECK(layer.textureSize.width == 64);
                CHECK(layer.textureSize.height == 48);
                REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
            }
            [host close];
        }
    }

    TEST_CASE("MetalCocoaHostResizeChangesTheExtentOnlyWhenRequested") {
        @autoreleasepool {
            auto* host = observed_window(true);
            auto* layer = (UnavailableMetalLayer*)host.contentView.layer;
            const auto request = attached_request(host, true);
            {
                window_device window;
                REQUIRE(khaoz_test_open_metal_window(&request, &window.owner, nullptr) == KHAOZ_OK);
                std::array<uint32_t, 2> extent{32, 24};
                bool notified = true;
                SUBCASE("A notified resize keeps the open-time extent") {}
                SUBCASE("A notified resize keeps an earlier pixel request") {
                    extent = {52, 40};
                    request_extent(window.owner, extent);
                    REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
                }
                SUBCASE("A polled resize keeps the open-time extent") { notified = false; }
                const auto old = read_frame(window.owner);
                REQUIRE(old.width == extent[0]);
                if (notified)
                    [host setContentSize:NSMakeSize(48, 36)];
                else
                    [host.contentView setBoundsSize:NSMakeSize(48, 36)];
                REQUIRE(host.contentView.bounds.size.width == 48);
                if (notified)
                    notify(host, NSWindowDidResizeNotification);
                REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
                const auto kept = read_frame(window.owner);
                CHECK(kept.generation == old.generation);
                CHECK(kept.width == extent[0]);
                CHECK(kept.height == extent[1]);
                CHECK(layer.drawableSize.width == extent[0]);
                CHECK(layer.drawableSize.height == extent[1]);
                clear_and_submit(window.owner, kept.framebuffer);
                CHECK(read_frame(window.owner).acquisitions == 1);
                CHECK(layer.textureSize.width == extent[0]);
                CHECK(layer.textureSize.height == extent[1]);

                request_extent(window.owner, {48, 36});
                REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
                const auto forwarded = read_frame(window.owner);
                CHECK(forwarded.presents == 1);
                CHECK(forwarded.generation > old.generation);
                CHECK(forwarded.width == 48);
                CHECK(forwarded.height == 36);
                CHECK(layer.drawableSize.width == 48);
                CHECK(layer.drawableSize.height == 36);
                clear_and_submit(window.owner, forwarded.framebuffer);
                CHECK(read_frame(window.owner).acquisitions == 2);
                CHECK(layer.textureSize.width == 48);
                CHECK(layer.textureSize.height == 36);
                REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
            }
            [host close];
        }
    }

    TEST_CASE("MetalCocoaInterruptedOpenTakesTheExtentFromTheFirstStableSample") {
        @autoreleasepool {
            auto* host = observed_window(true);
            auto* layer = (UnavailableMetalLayer*)host.contentView.layer;
            [host.contentView setBoundsSize:NSMakeSize(48, 36)];
            const auto request = attached_request(host, true);
            __weak MetricsWindow* weak_host = host;
            __block int remaining_queries = 16;
            host.beforeScaleQuery = ^{
              REQUIRE(remaining_queries-- > 0);
              notify(weak_host, NSWindowDidResizeNotification);
            };
            {
                window_device window;
                REQUIRE(khaoz_test_open_metal_window(&request, &window.owner, nullptr) == KHAOZ_OK);
                const auto opened = read_frame(window.owner);
                CHECK(opened.width == request.width);
                CHECK(opened.height == request.height);
                clear_and_submit(window.owner, opened.framebuffer);
                CHECK(read_frame(window.owner).acquisitions == 0);
                std::array<uint32_t, 2> extent{48, 36};
                SUBCASE("The stable host sample supplies the extent") {}
                SUBCASE("A pixel request made before the stable sample wins") {
                    extent = {52, 40};
                    request_extent(window.owner, extent);
                }
                host.beforeScaleQuery = nil;
                REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
                const auto settled = read_frame(window.owner);
                CHECK(settled.presents == 0);
                CHECK(settled.width == extent[0]);
                CHECK(settled.height == extent[1]);
                CHECK(layer.drawableSize.width == extent[0]);
                CHECK(layer.drawableSize.height == extent[1]);
                clear_and_submit(window.owner, settled.framebuffer);
                CHECK(read_frame(window.owner).acquisitions == 1);
                CHECK(layer.textureSize.width == extent[0]);
                CHECK(layer.textureSize.height == extent[1]);

                [host.contentView setBoundsSize:NSMakeSize(60, 44)];
                notify(host, NSWindowDidResizeNotification);
                REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
                CHECK(read_frame(window.owner).width == extent[0]);
                CHECK(layer.drawableSize.width == extent[0]);
            }
            [host close];
        }
    }

    TEST_CASE("MetalCocoaInterruptedOpenStaysGatedUntilAnOwnerBoundaryAppliesTheHost") {
        @autoreleasepool {
            auto* host = observed_window(true);
            auto* layer = (UnavailableMetalLayer*)host.contentView.layer;
            const auto request = attached_request(host, true);
            bool interrupted{};
            SUBCASE("A stable open acquires after an unchanged notification") {}
            SUBCASE("An interrupted open waits for the owner boundary") {
                interrupted = true;
                __weak MetricsWindow* weak_host = host;
                __block int remaining_queries = 16;
                host.beforeScaleQuery = ^{
                  REQUIRE(remaining_queries-- > 0);
                  notify(weak_host, NSWindowDidResizeNotification);
                };
            }
            {
                window_device window;
                REQUIRE(khaoz_test_open_metal_window(&request, &window.owner, nullptr) == KHAOZ_OK);
                host.beforeScaleQuery = nil;
                const auto opened = read_frame(window.owner);
                REQUIRE(opened.width == 32);
                REQUIRE(opened.height == 24);
                notify(host, NSWindowDidChangeBackingPropertiesNotification);
                clear_and_submit(window.owner, opened.framebuffer);
                CHECK(layer.acquireCalls == (interrupted ? 0 : 1));
                CHECK(read_frame(window.owner).acquisitions == (interrupted ? 0 : 1));
                REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
                const auto applied = read_frame(window.owner);
                CHECK(applied.presents == (interrupted ? 0 : 1));
                CHECK(applied.width == 32);
                CHECK(applied.height == 24);
                clear_and_submit(window.owner, applied.framebuffer);
                CHECK(read_frame(window.owner).acquisitions == (interrupted ? 1 : 2));
                CHECK(layer.textureSize.width == 32);
                CHECK(layer.textureSize.height == 24);
                REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
                CHECK(read_frame(window.owner).presents == (interrupted ? 1 : 2));
            }
            [host close];
        }
    }

    TEST_CASE("MetalCocoaInterruptedOpenRecoversFromAnOversizedHostSample") {
        @autoreleasepool {
            auto* host = observed_window(true);
            auto* layer = (UnavailableMetalLayer*)host.contentView.layer;
            [host.contentView setBoundsSize:NSMakeSize(9000, 24)];
            const auto request = attached_request(host, true);
            __weak MetricsWindow* weak_host = host;
            __block int remaining_queries = 16;
            host.beforeScaleQuery = ^{
              REQUIRE(remaining_queries-- > 0);
              notify(weak_host, NSWindowDidResizeNotification);
            };
            {
                window_device window;
                REQUIRE(khaoz_test_open_metal_window(&request, &window.owner, nullptr) == KHAOZ_OK);
                host.beforeScaleQuery = nil;
                const auto opened = read_frame(window.owner);
                bool vsync_toggled = false;
                SUBCASE("The first stable sample is within the texture limit") {}
                SUBCASE("The first stable sample exceeds the texture limit") {
                    const khaoz_gpu_presentation_config vsync{
                        sizeof(vsync), KHAOZ_GPU_DESCRIPTOR_VERSION, KHAOZ_GPU_PRESENTATION_FIELD_VSYNC, 0, 0, 0, 0};
                    REQUIRE(khaoz_gpu_device_configure_presentation(window.owner, &vsync, nullptr) == KHAOZ_OK);
                    vsync_toggled = true;
                    host.testScale = 2;
                    khaoz_gpu_refusal refusal{};
                    CHECK(khaoz_gpu_device_frame_boundary(window.owner, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
                    CHECK(refusal.reason == KHAOZ_GPU_REASON_INVALID_ARGUMENT);
                    const auto refused = read_frame(window.owner);
                    CHECK(refused.generation == opened.generation);
                    CHECK(refused.width == opened.width);
                    CHECK(layer.drawableSize.width == opened.width);
                    CHECK(layer.displaySyncEnabled);
                    CHECK((refused.flags & KHAOZ_GPU_PRESENTATION_VSYNC) != 0);
                    clear_and_submit(window.owner, opened.framebuffer);
                    CHECK(read_frame(window.owner).acquisitions == 0);
                    host.testScale = 1;
                }
                REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
                const auto seeded = read_frame(window.owner);
                CHECK(layer.displaySyncEnabled == !vsync_toggled);
                CHECK(((seeded.flags & KHAOZ_GPU_PRESENTATION_VSYNC) != 0) == !vsync_toggled);
                CHECK(seeded.presents == 0);
                CHECK(seeded.width == 9000);
                CHECK(seeded.height == 24);
                CHECK(layer.drawableSize.width == 9000);
                clear_and_submit(window.owner, seeded.framebuffer);
                CHECK(read_frame(window.owner).acquisitions == 1);
                CHECK(layer.textureSize.width == 9000);
                REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
                CHECK(read_frame(window.owner).presents == 1);
            }
            [host close];
        }
    }

    TEST_CASE("MetalCocoaNestedNotificationsInvalidateAnAcquireInProgress") {
        const struct {
            const char* label;
            NSNotificationName notification;
            bool nested;
        } cases[] = {
            {"Direct expose", NSWindowDidExposeNotification, false},
            {"Expose during occlusion sampling", NSWindowDidExposeNotification, true},
            {"Restore during occlusion sampling", NSWindowDidDeminiaturizeNotification, true},
            {"Resize during occlusion sampling", NSWindowDidResizeNotification, true},
            {"Backing change during occlusion sampling", NSWindowDidChangeBackingPropertiesNotification, true},
            {"Occlusion change during occlusion sampling", NSWindowDidChangeOcclusionStateNotification, true},
            {"Minimize during occlusion sampling", NSWindowDidMiniaturizeNotification, true},
        };
        for (const auto& row : cases) {
            SUBCASE(row.label) {
                @autoreleasepool {
                    auto* host = observed_window(true);
                    const auto request = attached_request(host, true);
                    {
                        window_device window;
                        REQUIRE(khaoz_test_open_metal_window(&request, &window.owner, nullptr) == KHAOZ_OK);
                        const auto old = read_frame(window.owner);
                        const auto notification = row.notification;
                        const auto nested = row.nested;
                        during_next_acquire(host, ^(MetricsWindow* current) {
                          if (nested) {
                              during_metrics_sample(current, ^(MetricsWindow* sampling) {
                                notify(sampling, notification);
                              });
                          } else {
                              notify(current, notification);
                          }
                        });
                        clear_and_submit(window.owner, old.framebuffer);
                        CHECK(read_frame(window.owner).acquisitions == 0);
                        REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
                        const auto recovered = read_frame(window.owner);
                        CHECK(recovered.presents == 0);
                        CHECK(recovered.width == old.width);
                        CHECK(recovered.height == old.height);
                        clear_and_submit(window.owner, recovered.framebuffer);
                        CHECK(read_frame(window.owner).acquisitions == 1);
                        REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
                        CHECK(read_frame(window.owner).presents == 1);
                    }
                    [host close];
                }
            }
        }
    }

    TEST_CASE("MetalCocoaNestedResizeInvalidatesTheAcquireAndKeepsTheExtent") {
        @autoreleasepool {
            auto* host = observed_window(true);
            auto* layer = (UnavailableMetalLayer*)host.contentView.layer;
            const auto request = attached_request(host, true);
            {
                window_device window;
                REQUIRE(khaoz_test_open_metal_window(&request, &window.owner, nullptr) == KHAOZ_OK);
                const auto old = read_frame(window.owner);
                std::array<uint32_t, 2> expected{old.width, old.height};
                SUBCASE("Worker finishes after delivery and before publication") {
                    const auto owner = window.owner;
                    std::latch entered(1), complete_acquire(1);
                    auto* entered_gate = &entered;
                    auto* resume_gate = &complete_acquire;
                    layer.beforeAcquire = ^{
                      entered_gate->count_down();
                      resume_gate->wait();
                    };
                    std::jthread worker([&] {
                        clear_and_submit(owner, old.framebuffer);
                        if (!entered.try_wait())
                            entered.count_down();
                    });
                    entered.wait();
                    auto* writer = &worker;
                    during_metrics_sample(host, ^(MetricsWindow* sampling) {
                      [sampling.contentView setBoundsSize:NSMakeSize(48, 36)];
                      notify(sampling, NSWindowDidResizeNotification);
                      resume_gate->count_down();
                      writer->join();
                    });
                    if (worker.joinable()) {
                        complete_acquire.count_down();
                        worker.join();
                        FAIL("The worker never finished inside the nested resize");
                    }
                    CHECK(layer.textureSize.width == old.width);
                    layer.beforeAcquire = nil;
                }
                SUBCASE("Acquire returns after the nested resize publishes") {
                    SUBCASE("Keep the open-time extent") {}
                    SUBCASE("Apply an extent requested before the nested resize") {
                        expected = {52, 40};
                        request_extent(window.owner, expected);
                    }
                    during_next_acquire(host, ^(MetricsWindow* current) {
                      during_metrics_sample(current, ^(MetricsWindow* sampling) {
                        [sampling.contentView setBoundsSize:NSMakeSize(48, 36)];
                        notify(sampling, NSWindowDidResizeNotification);
                      });
                    });
                    clear_and_submit(window.owner, old.framebuffer);
                    SUBCASE("Apply an extent requested after the nested resize publishes") {
                        expected = {52, 40};
                        request_extent(window.owner, expected);
                    }
                }
                CHECK(read_frame(window.owner).acquisitions == 0);
                REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
                const auto recovered = read_frame(window.owner);
                CHECK(recovered.framebuffer == old.framebuffer);
                CHECK(recovered.presents == 0);
                CHECK(recovered.width == expected[0]);
                CHECK(recovered.height == expected[1]);
                CHECK(layer.drawableSize.width == expected[0]);
                CHECK(layer.drawableSize.height == expected[1]);
                clear_and_submit(window.owner, recovered.framebuffer);
                CHECK(read_frame(window.owner).acquisitions == 1);
                CHECK(layer.textureSize.width == expected[0]);
                CHECK(layer.textureSize.height == expected[1]);
                REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
                CHECK(read_frame(window.owner).presents == 1);
            }
            [host close];
        }
    }

    TEST_CASE("MetalCocoaInvalidatedMetricsRetryAtTheNextFrameBoundary") {
        @autoreleasepool {
            auto* host = observed_window(true);
            const auto request = attached_request(host, true);
            {
                window_device window;
                REQUIRE(khaoz_test_open_metal_window(&request, &window.owner, nullptr) == KHAOZ_OK);
                const auto old = read_frame(window.owner);
                auto* layer = (UnavailableMetalLayer*)host.contentView.layer;
                __block bool resize_during_sample{};
                bool request_while_invalidated{};
                bool later_backing_notification{};
                SUBCASE("A request made before sampling is exhausted applies while metrics are invalidated") {
                    request_while_invalidated = true;
                }
                SUBCASE("A request made while a real resize is unsampled applies at that boundary") {
                    request_while_invalidated = true;
                    resize_during_sample = true;
                }
                SUBCASE("A later request applies when only the invalidation clears") {}
                SUBCASE("A later request follows an exhausted real resize") { resize_during_sample = true; }
                SUBCASE("A backing notification after the request leaves the extent alone") {
                    later_backing_notification = true;
                }
                __weak MetricsWindow* weak_host = host;
                __block int remaining_queries = 16;
                during_next_acquire(host, ^(MetricsWindow* current) {
                  current.beforeScaleQuery = ^{
                    REQUIRE(remaining_queries-- > 0);
                    if (resize_during_sample) {
                        resize_during_sample = false;
                        [weak_host.contentView setBoundsSize:NSMakeSize(48, 36)];
                    }
                    notify(weak_host, NSWindowDidResizeNotification);
                  };
                  notify(current, NSWindowDidChangeOcclusionStateNotification);
                });
                clear_and_submit(window.owner, old.framebuffer);
                CHECK(read_frame(window.owner).acquisitions == 0);
                if (request_while_invalidated)
                    request_extent(window.owner, {52, 40});
                REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
                const auto invalidated = read_frame(window.owner);
                CHECK(invalidated.presents == 0);
                CHECK(invalidated.width == (request_while_invalidated ? 52 : old.width));
                CHECK(invalidated.height == (request_while_invalidated ? 40 : old.height));
                CHECK(layer.drawableSize.width == invalidated.width);
                CHECK(layer.drawableSize.height == invalidated.height);
                clear_and_submit(window.owner, old.framebuffer);
                CHECK(read_frame(window.owner).acquisitions == 0);
                host.beforeScaleQuery = nil;

                request_extent(window.owner, {52, 40});
                if (later_backing_notification) {
                    host.testScale = 2;
                    notify(host, NSWindowDidChangeBackingPropertiesNotification);
                }
                REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
                const auto recovered = read_frame(window.owner);
                CHECK(recovered.presents == 0);
                CHECK(recovered.width == 52);
                CHECK(recovered.height == 40);
                CHECK(layer.drawableSize.width == 52);
                CHECK(layer.drawableSize.height == 40);
                CHECK(layer.contentsScale == (later_backing_notification ? 2 : 1));
                clear_and_submit(window.owner, recovered.framebuffer);
                CHECK(read_frame(window.owner).acquisitions == 1);
                CHECK(layer.textureSize.width == 52);
                CHECK(layer.textureSize.height == 40);
                REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
                CHECK(read_frame(window.owner).presents == 1);
            }
            [host close];
        }
    }

    TEST_CASE("MetalCocoaPolledScaleChangeKeepsTheExtent") {
        @autoreleasepool {
            auto* host = observed_window(true);
            auto* layer = (UnavailableMetalLayer*)host.contentView.layer;
            const auto request = attached_request(host, true);
            {
                window_device window;
                REQUIRE(khaoz_test_open_metal_window(&request, &window.owner, nullptr) == KHAOZ_OK);
                const auto old = read_frame(window.owner);
                std::array<uint32_t, 2> expected{old.width, old.height};
                SUBCASE("The open-time extent stays") {}
                SUBCASE("A pixel request stays") {
                    expected = {52, 40};
                    request_extent(window.owner, expected);
                }
                host.testScale = 2;
                REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
                CHECK(layer.contentsScale == 2);
                CHECK(read_frame(window.owner).width == expected[0]);
                CHECK(read_frame(window.owner).height == expected[1]);
                CHECK(layer.drawableSize.width == expected[0]);
                CHECK(layer.drawableSize.height == expected[1]);
                clear_and_submit(window.owner, old.framebuffer);
                CHECK(read_frame(window.owner).acquisitions == 1);
                CHECK(layer.textureSize.width == expected[0]);
                CHECK(layer.textureSize.height == expected[1]);
                REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
                CHECK(read_frame(window.owner).presents == 1);
                CHECK(layer.drawableSize.width == expected[0]);
                CHECK(layer.drawableSize.height == expected[1]);
            }
            [host close];
        }
    }

    TEST_CASE("MetalCocoaColorSpaceNotificationOnlyInvalidatesTheDrawable") {
        @autoreleasepool {
            auto* host = observed_window(true);
            auto* layer = (UnavailableMetalLayer*)host.contentView.layer;
            const auto request = attached_request(host, true);
            {
                window_device window;
                REQUIRE(khaoz_test_open_metal_window(&request, &window.owner, nullptr) == KHAOZ_OK);
                host.testScale = 2;
                REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
                request_extent(window.owner, {52, 40});
                bool applied{};
                SUBCASE("The request is still pending") {}
                SUBCASE("The request has been applied") {
                    applied = true;
                    REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
                }
                const auto old = read_frame(window.owner);
                during_next_acquire(host, ^(MetricsWindow* current) {
                  notify(current, NSWindowDidChangeBackingPropertiesNotification);
                });
                clear_and_submit(window.owner, old.framebuffer);
                CHECK(read_frame(window.owner).acquisitions == 0);
                REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
                const auto after = read_frame(window.owner);
                CHECK(after.presents == 0);
                CHECK((after.generation == old.generation) == applied);
                CHECK(after.width == 52);
                CHECK(after.height == 40);
                CHECK(layer.contentsScale == 2);
                CHECK(layer.drawableSize.width == 52);
                CHECK(layer.drawableSize.height == 40);
                clear_and_submit(window.owner, after.framebuffer);
                CHECK(read_frame(window.owner).acquisitions == 1);
                CHECK(layer.textureSize.width == 52);
                CHECK(layer.textureSize.height == 40);
                REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
                CHECK(read_frame(window.owner).presents == 1);
            }
            [host close];
        }
    }

    TEST_CASE("MetalCocoaKeepsAppliedGeometryWhileBoundsAndScaleAreUnstable") {
        @autoreleasepool {
            auto* host = observed_window(true);
            auto* layer = (UnavailableMetalLayer*)host.contentView.layer;
            const auto request = attached_request(host, true);
            {
                window_device window;
                REQUIRE(khaoz_test_open_metal_window(&request, &window.owner, nullptr) == KHAOZ_OK);
                const auto old = read_frame(window.owner);
                const khaoz_gpu_presentation_config vsync{
                    sizeof(vsync), KHAOZ_GPU_DESCRIPTOR_VERSION, KHAOZ_GPU_PRESENTATION_FIELD_VSYNC, 0, 0, 0, 0};
                REQUIRE(khaoz_gpu_device_configure_presentation(window.owner, &vsync, nullptr) == KHAOZ_OK);
                auto* view = host.contentView;
                [view setBoundsSize:NSMakeSize(9000, 24)];
                __weak MetricsWindow* weak_host = host;
                host.testScale = 1;
                __block bool changing{};
                host.beforeScaleQuery = ^{
                  if (changing)
                      return;
                  changing = true;
                  auto* current = weak_host;
                  const CGFloat scale = current.testScale == 1 ? 2 : 1;
                  current.testScale = scale;
                  [current.contentView setBoundsSize:NSMakeSize(9000 / scale, 24 / scale)];
                  notify(current, NSWindowDidChangeBackingPropertiesNotification);
                  changing = false;
                };
                const auto boundary = khaoz_gpu_device_frame_boundary(window.owner, nullptr);
                host.beforeScaleQuery = nil;
                REQUIRE(boundary == KHAOZ_OK);
                const auto pending = read_frame(window.owner);
                CHECK_FALSE(layer.displaySyncEnabled);
                CHECK(pending.generation == old.generation);
                CHECK(pending.width == old.width);
                CHECK(layer.drawableSize.width == old.width);
                CHECK(layer.contentsScale == 1);
                clear_and_submit(window.owner, old.framebuffer);
                CHECK(read_frame(window.owner).acquisitions == 0);

                const CGFloat settled_scale = host.testScale;
                REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
                const auto settled = read_frame(window.owner);
                CHECK(settled.generation == old.generation);
                CHECK(settled.width == old.width);
                CHECK(layer.drawableSize.width == old.width);
                CHECK(layer.contentsScale == settled_scale);
                clear_and_submit(window.owner, old.framebuffer);
                CHECK(read_frame(window.owner).acquisitions == 1);
                CHECK(layer.textureSize.width == old.width);

                request_extent(window.owner, {9000, 24});
                REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
                CHECK(read_frame(window.owner).width == 9000);
                CHECK(layer.drawableSize.width == 9000);
                clear_and_submit(window.owner, old.framebuffer);
                CHECK(read_frame(window.owner).acquisitions == 2);
                CHECK(layer.textureSize.width == 9000);
                REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
            }
            [host close];
        }
    }

    TEST_CASE("MetalRejectsAnActualDrawableTextureOfTheWrongSize") {
        @autoreleasepool {
            auto* layer = [UnavailableMetalLayer layer];
            const auto request = window_request(layer);
            window_device window;
            REQUIRE(khaoz_test_open_metal_layer(&request, &window.owner, nullptr) == KHAOZ_OK);
            const auto initial = read_frame(window.owner);

            layer.drawableSize = CGSizeMake(40, 28);
            clear_and_submit(window.owner, initial.framebuffer);
            CHECK(layer.textureSize.width == 40);
            CHECK(read_frame(window.owner).acquisitions == 0);
            REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
            CHECK(read_frame(window.owner).presents == 0);

            layer.drawableSize = CGSizeMake(32, 24);
            clear_and_submit(window.owner, initial.framebuffer);
            CHECK(layer.textureSize.width == 32);
            CHECK(read_frame(window.owner).acquisitions == 1);
            REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
            CHECK(read_frame(window.owner).presents == 1);
        }
    }

    TEST_CASE("MetalCocoaCloseRetainsTheDeviceWhileTheUnpresentedWriterIsInFlight") {
        @autoreleasepool {
            auto* layer = [CAMetalLayer layer];
            const auto request = window_request(layer);
            window_device window;
            REQUIRE(khaoz_test_open_metal_layer(&request, &window.owner, nullptr) == KHAOZ_OK);
            const auto owner = window.owner;
            const auto list = begin_frame(owner, read_frame(owner).framebuffer);
            const khaoz_gpu_color_clear_desc clear{sizeof(clear), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 1, 0, 1, 1};
            REQUIRE(khaoz_gpu_commands_clear_color(owner, list, &clear, nullptr) == KHAOZ_OK);
            void* event{};
            REQUIRE(khaoz_test_metal_hold_commands(owner, list, &event, nullptr) == KHAOZ_OK);
            std::unique_ptr<void, decltype(&khaoz_test_metal_release_commands)> gate(event,
                                                                                     khaoz_test_metal_release_commands);
            REQUIRE(khaoz_gpu_commands_end(owner, list, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_submit(owner, list, nullptr, 0, nullptr) == KHAOZ_OK);
            khaoz_gpu_refusal refusal{};
            const auto status = khaoz_gpu_device_destroy(owner, &refusal);
            gate.reset();
            if (status == KHAOZ_OK)
                window.owner = 0;

            REQUIRE(status == KHAOZ_ERROR_FAULTED);
            CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE);
            CHECK(refusal.subject == owner);
            CHECK(refusal.actual_kind == KHAOZ_GPU_WINDOW_COCOA);
            REQUIRE(refusal.driver_call != nullptr);
            CHECK(std::string_view{refusal.driver_call} == "MTLCommandBuffer.renderCompletion");
            CHECK(khaoz_gpu_device_frame_boundary(owner, nullptr) == KHAOZ_ERROR_STALE_HANDLE);
            require_owner_close(window);
            REQUIRE(khaoz_test_open_metal_layer(&request, &window.owner, nullptr) == KHAOZ_OK);
            CHECK(window.owner != owner);
            REQUIRE(read_frame(window.owner).framebuffer != 0);
        }
    }

    TEST_CASE("MetalCocoaCloseRetiresTheMatchingDrawableAcrossResize") {
        @autoreleasepool {
            auto* layer = (__bridge_transfer CAMetalLayer*)khaoz_test_metal_new_layer();
            void* const host = (__bridge void*)layer;
            const auto request = window_request(layer);
            window_device window;
            bool hold_present_buffer = false;
            bool hold_drawable = false;
            bool wrong_drawable_callback = false;
            SUBCASE("the present buffer is still executing") { hold_present_buffer = true; }
            SUBCASE("the earlier drawable is still retained") { hold_drawable = true; }
            SUBCASE("the earlier handler reports a different drawable") {
                hold_drawable = wrong_drawable_callback = true;
            }
            SUBCASE("both drawables retire") {}
            if (!hold_present_buffer)
                khaoz_test_metal_control_presented_handler(host);
            REQUIRE(khaoz_test_open_metal_layer(&request, &window.owner, nullptr) == KHAOZ_OK);
            const auto owner = window.owner;
            const auto framebuffer = read_frame(owner).framebuffer;
            const auto release = khaoz_test_metal_release_observed_drawable;
            std::unique_ptr<void, decltype(release)> first(nullptr, release);
            std::unique_ptr<void, decltype(release)> second(nullptr, release);
            std::unique_ptr<void, decltype(&khaoz_test_metal_release_commands)> gate(
                hold_present_buffer ? khaoz_test_metal_hold_present(host) : nullptr, khaoz_test_metal_release_commands);
            clear_and_submit(owner, framebuffer);
            request_extent(owner, {48, 32});
            REQUIRE(khaoz_gpu_device_frame_boundary(owner, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_test_metal_wait_writer(owner, nullptr) == KHAOZ_OK);
            if (hold_present_buffer) {
                REQUIRE(gate != nullptr);
            } else {
                first.reset(khaoz_test_metal_take_observed_drawable(host));
                REQUIRE(first != nullptr);
                REQUIRE(khaoz_test_metal_wait_present_buffer(owner));
                clear_and_submit(owner, framebuffer);
                REQUIRE(khaoz_gpu_device_frame_boundary(owner, nullptr) == KHAOZ_OK);
                REQUIRE(khaoz_test_metal_wait_present_buffer(owner));
                second.reset(khaoz_test_metal_take_observed_drawable(host));
                REQUIRE(second != nullptr);
                CHECK(read_frame(owner).presents == 2);
                if (hold_drawable) {
                    if (wrong_drawable_callback)
                        REQUIRE(khaoz_test_metal_deliver_presented({.source = first.get(), .reported = second.get()}));
                    REQUIRE(khaoz_test_metal_deliver_presented({.source = second.get(), .reported = second.get()}));
                } else {
                    first.reset();
                    second.reset();
                }
            }

            CHECK(khaoz_gpu_device_drain_for_close(owner, 0, nullptr) == KHAOZ_OK);
            if (hold_present_buffer)
                CHECK(khaoz_test_metal_wait_while_present_held(owner, gate.get()));
            khaoz_gpu_refusal refusal{};
            const auto status = khaoz_gpu_device_destroy(owner, &refusal);
            if (status == KHAOZ_OK)
                window.owner = 0;
            gate.reset();
            first.reset();

            if (hold_present_buffer || hold_drawable) {
                CHECK(status == KHAOZ_ERROR_FAULTED);
                CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE);
                CHECK(refusal.subject == owner);
                CHECK(refusal.actual_kind == KHAOZ_GPU_WINDOW_COCOA);
                if (refusal.driver_call != nullptr)
                    CHECK(std::string_view{refusal.driver_call} ==
                          (hold_present_buffer ? "MTLCommandBuffer.presentCompletion" : "CAMetalDrawable.retirement"));
                else
                    CHECK(refusal.driver_call != nullptr);
                if (window.owner != 0)
                    require_owner_close(window);
            } else {
                CHECK(status == KHAOZ_OK);
            }
        }
    }

    TEST_CASE("MetalLayerPresentsGoOnWhileTheSystemKeepsTheirDrawables") {
        @autoreleasepool {
            auto* layer = (__bridge_transfer CAMetalLayer*)khaoz_test_metal_new_layer();
            void* const host = (__bridge void*)layer;
            const auto request = window_request(layer);
            window_device window;
            khaoz_test_metal_control_presented_handler(host);
            REQUIRE(khaoz_test_open_metal_layer(&request, &window.owner, nullptr) == KHAOZ_OK);
            const auto framebuffer = read_frame(window.owner).framebuffer;
            const auto release = khaoz_test_metal_release_observed_drawable;
            std::vector<std::unique_ptr<void, decltype(release)>> drawables;
            for (uint64_t frame = 1; frame <= 130; ++frame) {
                clear_and_submit(window.owner, framebuffer);
                REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
                REQUIRE(read_frame(window.owner).presents == frame);
                REQUIRE(khaoz_test_metal_wait_present_buffer(window.owner));
                drawables.emplace_back(khaoz_test_metal_take_observed_drawable(host), release);
                REQUIRE(drawables.back() != nullptr);
                khaoz_test_metal_return_image(drawables.back().get());
            }

            khaoz_gpu_refusal refusal{};
            CHECK(khaoz_gpu_device_destroy(window.owner, &refusal) == KHAOZ_ERROR_FAULTED);
            CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE);
            drawables.clear();
            require_owner_close(window);
        }
    }

    TEST_CASE("MetalCocoaCloseRefusesWhileAWorkerIsInTheLayer") {
        @autoreleasepool {
            auto* layer = [UnavailableMetalLayer layer];
            layer.unavailable = YES;
            const auto request = window_request(layer);
            window_device window;
            REQUIRE(khaoz_test_open_metal_layer(&request, &window.owner, nullptr) == KHAOZ_OK);
            const auto owner = window.owner;
            const auto framebuffer = read_frame(owner).framebuffer;
            const auto list = begin_frame(owner, framebuffer);
            std::latch entered(1), resume(1);
            auto* entered_gate = &entered;
            auto* resume_gate = &resume;
            layer.beforeAcquire = ^{
              entered_gate->count_down();
              resume_gate->wait();
            };
            const khaoz_gpu_color_clear_desc clear{sizeof(clear), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 1, 0, 1, 1};
            khaoz_gpu_refusal write_refusal{};
            khaoz_status write_status{};
            std::jthread worker(
                [&] { write_status = khaoz_gpu_commands_clear_color(owner, list, &clear, &write_refusal); });

            entered.wait();
            khaoz_gpu_refusal refusal{};
            const auto status = khaoz_gpu_device_destroy(owner, &refusal);
            resume.count_down();
            worker.join();

            REQUIRE(status == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_QUEUE_BUSY);
            CHECK(refusal.subject == owner);
            CHECK(write_status == KHAOZ_OK);
            CHECK(read_frame(owner).acquisitions == 0);
            CHECK(read_frame(owner).framebuffer == framebuffer);
            require_owner_close(window);
        }
    }

    TEST_CASE("MetalCocoaCloseRefusesFromANotificationGetter") {
        @autoreleasepool {
            auto* host = observed_window(true);
            const auto request = attached_request(host, true);
            window_device window;
            REQUIRE(khaoz_test_open_metal_window(&request, &window.owner, nullptr) == KHAOZ_OK);
            const auto owner = window.owner;
            const auto old = read_frame(owner);
            __block khaoz_status status = KHAOZ_ERROR_STALE_HANDLE;
            __weak MetricsWindow* weak_host = host;
            host.beforeScaleQuery = ^{
              weak_host.beforeScaleQuery = nil;
              khaoz_gpu_refusal refusal{};
              status = khaoz_gpu_device_destroy(owner, &refusal);
              CHECK(status == KHAOZ_ERROR_INVALID_ARGUMENT);
              CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_QUEUE_BUSY);
              CHECK(refusal.subject == owner);
            };
            host.testScale = 2;
            notify(host, NSWindowDidChangeBackingPropertiesNotification);
            if (status == KHAOZ_OK)
                window.owner = 0;
            REQUIRE(status == KHAOZ_ERROR_INVALID_ARGUMENT);
            REQUIRE(khaoz_gpu_device_frame_boundary(owner, nullptr) == KHAOZ_OK);
            CHECK(host.contentView.layer.contentsScale == 2);
            CHECK(read_frame(owner).width == old.width);
            CHECK(read_frame(owner).framebuffer == old.framebuffer);
            require_owner_close(window);
            [host close];
        }
    }

    TEST_CASE("MetalCocoaCloseRefusesFromAPresentCallback") {
        @autoreleasepool {
            auto* layer = (__bridge_transfer CAMetalLayer*)khaoz_test_metal_new_layer();
            const auto request = window_request(layer);
            window_device window;
            REQUIRE(khaoz_test_open_metal_layer(&request, &window.owner, nullptr) == KHAOZ_OK);
            const auto owner = window.owner;
            const auto framebuffer = read_frame(owner).framebuffer;
            const auto list = begin_frame(owner, framebuffer);
            const khaoz_gpu_color_clear_desc clear{sizeof(clear), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 1, 0, 1, 1};
            REQUIRE(khaoz_gpu_commands_clear_color(owner, list, &clear, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_commands_end(owner, list, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_submit(owner, list, nullptr, 0, nullptr) == KHAOZ_OK);
            __block khaoz_gpu_refusal refusal{};
            __block khaoz_status status{};
            __block khaoz_status drain_status{};
            __block khaoz_gpu_refusal drain_refusal{};
            khaoz_test_metal_before_present((__bridge void*)layer, ^{
              drain_status = khaoz_gpu_device_drain_for_close(owner, 0, &drain_refusal);
              status = khaoz_gpu_device_destroy(owner, &refusal);
            });

            REQUIRE(khaoz_gpu_device_frame_boundary(owner, nullptr) == KHAOZ_OK);
            CHECK(drain_status == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(drain_refusal.reason == KHAOZ_GPU_REASON_WINDOW_QUEUE_BUSY);
            CHECK(drain_refusal.subject == owner);
            CHECK(drain_refusal.actual_kind == KHAOZ_GPU_WINDOW_COCOA);
            REQUIRE(status == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_QUEUE_BUSY);
            CHECK(refusal.subject == owner);
            CHECK(read_frame(owner).presents == 1);
            CHECK(khaoz_gpu_device_drain_for_close(owner, UINT64_MAX, nullptr) == KHAOZ_OK);
            require_owner_close(window);
        }
    }

    TEST_CASE("MetalCocoaPresentCompletesBeforeTheNextFrameWriter") {
        @autoreleasepool {
            auto* layer = (__bridge_transfer CAMetalLayer*)khaoz_test_metal_new_layer();
            const auto request = window_request(layer);
            window_device window;
            REQUIRE(khaoz_test_open_metal_layer(&request, &window.owner, nullptr) == KHAOZ_OK);
            const auto owner = window.owner;
            const auto framebuffer = read_frame(owner).framebuffer;
            const auto earlier = begin_frame(owner, framebuffer);
            const khaoz_gpu_color_clear_desc clear{sizeof(clear), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 1, 0, 1, 1};
            REQUIRE(khaoz_gpu_commands_clear_color(owner, earlier, &clear, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_commands_end(owner, earlier, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_submit(owner, earlier, nullptr, 0, nullptr) == KHAOZ_OK);

            khaoz_gpu_handle fence{};
            REQUIRE(khaoz_gpu_fence_create(owner, &fence, nullptr) == KHAOZ_OK);
            std::unique_ptr<void, decltype(&khaoz_test_metal_release_commands)> gate(nullptr,
                                                                                     khaoz_test_metal_release_commands);
            auto* const hold = &gate;
            bool resize_after_acquire = false;
            SUBCASE("No pending configuration") {}
            SUBCASE("Resize requested after the next acquire") { resize_after_acquire = true; }
            __block writer_attempt later{};
            khaoz_test_metal_before_present((__bridge void*)layer, ^{
              later = std::async(std::launch::async, [&] {
                          const auto list = begin_frame(owner, framebuffer);
                          REQUIRE(khaoz_gpu_commands_clear_color(owner, list, &clear, nullptr) == KHAOZ_OK);
                          void* event{};
                          REQUIRE(khaoz_test_metal_hold_commands(owner, list, &event, nullptr) == KHAOZ_OK);
                          hold->reset(event);
                          REQUIRE(khaoz_gpu_commands_end(owner, list, nullptr) == KHAOZ_OK);
                          writer_attempt result{.list = list};
                          result.status = khaoz_gpu_submit(owner, list, &fence, 1, &result.refusal);
                          return result;
                      }).get();
              if (resize_after_acquire)
                  request_extent(owner, {48, 32});
            });

            REQUIRE(khaoz_gpu_device_frame_boundary(owner, nullptr) == KHAOZ_OK);
            CHECK(later.status == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(later.refusal.reason == KHAOZ_GPU_REASON_WINDOW_QUEUE_BUSY);
            CHECK(later.refusal.subject == owner);
            if (later.status != KHAOZ_OK)
                REQUIRE(khaoz_gpu_submit(owner, later.list, &fence, 1, nullptr) == KHAOZ_OK);

            REQUIRE(khaoz_test_metal_wait_present_buffer(owner));
            uint32_t completed{};
            REQUIRE(khaoz_gpu_fence_signaled(owner, fence, &completed, nullptr) == KHAOZ_OK);
            CHECK(completed == 0);
            if (resize_after_acquire) {
                CHECK(read_frame(owner).width == 32);
                gate.reset();
                REQUIRE(khaoz_gpu_device_frame_boundary(owner, nullptr) == KHAOZ_OK);
                CHECK(read_frame(owner).width == 48);
            }
        }
    }

    TEST_CASE("MetalWorkerBindsTheBorrowedFramebufferDuringResize") {
        @autoreleasepool {
            auto* layer = [UnavailableMetalLayer layer];
            const auto request = window_request(layer);
            window_device window;
            REQUIRE(khaoz_test_open_metal_layer(&request, &window.owner, nullptr) == KHAOZ_OK);
            const auto owner = window.owner;
            const auto old = read_frame(owner);
            khaoz_gpu_handle list{};
            REQUIRE(khaoz_gpu_commands_create(owner, &list, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_commands_begin(owner, list, nullptr) == KHAOZ_OK);
            request_extent(owner, {48, 32});

            std::latch resizing(1);
            auto* gate = &resizing;
            layer.afterResize = ^{
              gate->count_down();
            };
            khaoz_status binding{};
            std::jthread worker([&] {
                resizing.wait();
                binding = khaoz_gpu_commands_set_framebuffer(owner, list, old.framebuffer, nullptr, nullptr);
            });
            const auto boundary = khaoz_gpu_device_frame_boundary(owner, nullptr);
            layer.afterResize = nil;
            const bool overlapped_resize = resizing.try_wait();
            if (!overlapped_resize)
                resizing.count_down();
            worker.join();

            REQUIRE(boundary == KHAOZ_OK);
            REQUIRE(overlapped_resize);
            REQUIRE(binding == KHAOZ_OK);
            const auto resized = read_frame(owner);
            CHECK(resized.framebuffer == old.framebuffer);
            CHECK(resized.generation > old.generation);
            CHECK(resized.acquisitions == 0);
            const khaoz_gpu_color_clear_desc clear{sizeof(clear), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 1, 0, 1, 1};
            REQUIRE(khaoz_gpu_commands_clear_color(owner, list, &clear, nullptr) == KHAOZ_OK);
            CHECK(layer.textureSize.width == 48);
            CHECK(layer.textureSize.height == 32);
        }
    }

    TEST_CASE("MetalCocoaPendingResizeExcludesTheNextAcquireUntilApplied") {
        @autoreleasepool {
            auto* layer = (__bridge_transfer CAMetalLayer*)khaoz_test_metal_new_layer();
            const auto request = window_request(layer);
            window_device window;
            REQUIRE(khaoz_test_open_metal_layer(&request, &window.owner, nullptr) == KHAOZ_OK);
            const auto owner = window.owner;
            const auto old = read_frame(owner);
            clear_and_submit(owner, old.framebuffer);
            bool queue_during_present = false;
            SUBCASE("Resize pending when the boundary starts") { request_extent(owner, {48, 32}); }
            SUBCASE("Resize requested during drawable scheduling") { queue_during_present = true; }

            __block writer_attempt next{};
            khaoz_test_metal_before_present((__bridge void*)layer, ^{
              if (queue_during_present)
                  request_extent(owner, {48, 32});
              next.list = begin_frame(owner, old.framebuffer);
              const khaoz_gpu_color_clear_desc clear{sizeof(clear), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 1, 0, 1, 1};
              next.status = khaoz_gpu_commands_clear_color(owner, next.list, &clear, &next.refusal);
            });

            REQUIRE(khaoz_gpu_device_frame_boundary(owner, nullptr) == KHAOZ_OK);
            CHECK(next.status == KHAOZ_ERROR_UNSUPPORTED);
            CHECK(next.refusal.reason == KHAOZ_GPU_REASON_WINDOW_FRAME_UNAVAILABLE);
            CHECK(next.refusal.subject == old.framebuffer);
            CHECK(read_frame(owner).acquisitions == 1);
            CHECK(read_frame(owner).width == 48);
            CHECK(layer.drawableSize.width == 48);

            const khaoz_gpu_color_clear_desc clear{sizeof(clear), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 1, 0, 1, 1};
            REQUIRE(khaoz_gpu_commands_clear_color(owner, next.list, &clear, nullptr) == KHAOZ_OK);
            CHECK(read_frame(owner).acquisitions == 2);
            REQUIRE(khaoz_gpu_commands_end(owner, next.list, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_submit(owner, next.list, nullptr, 0, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_device_frame_boundary(owner, nullptr) == KHAOZ_OK);
        }
    }

    TEST_CASE("MetalCocoaCaptureRequestDuringPresentGatesTheNextAcquire") {
        @autoreleasepool {
            auto* layer = (__bridge_transfer CAMetalLayer*)khaoz_test_metal_new_layer();
            const auto request = window_request(layer);
            window_device window;
            REQUIRE(khaoz_test_open_metal_layer(&request, &window.owner, nullptr) == KHAOZ_OK);
            const auto owner = window.owner;
            const auto old = read_frame(owner);
            const auto framebuffer = old.framebuffer;
            clear_and_submit(owner, framebuffer);
            const khaoz_gpu_presentation_config capture{
                sizeof(capture), KHAOZ_GPU_DESCRIPTOR_VERSION, KHAOZ_GPU_PRESENTATION_FIELD_CAPTURE, 0, 0, 0, 1};
            const khaoz_gpu_color_clear_desc clear{sizeof(clear), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 1, 0, 1, 1};

            __block writer_attempt next{};
            khaoz_test_metal_before_present((__bridge void*)layer, ^{
              REQUIRE(khaoz_gpu_device_configure_presentation(owner, &capture, nullptr) == KHAOZ_OK);
              CHECK(layer.framebufferOnly);
              next.list = begin_frame(owner, framebuffer);
              next.status = khaoz_gpu_commands_clear_color(owner, next.list, &clear, &next.refusal);
            });

            REQUIRE(khaoz_gpu_device_frame_boundary(owner, nullptr) == KHAOZ_OK);
            CHECK(next.status == KHAOZ_ERROR_UNSUPPORTED);
            CHECK(next.refusal.reason == KHAOZ_GPU_REASON_WINDOW_FRAME_UNAVAILABLE);
            CHECK(next.refusal.subject == framebuffer);
            auto updated = read_frame(owner);
            CHECK((updated.flags & KHAOZ_GPU_PRESENTATION_CAPTURE_REQUESTED) != 0);
            CHECK((updated.flags & KHAOZ_GPU_PRESENTATION_CAPTURE_ENABLED) == 0);
            CHECK(updated.acquisitions == old.acquisitions + 1);
            CHECK(updated.generation > old.generation);
            CHECK_FALSE(layer.framebufferOnly);

            REQUIRE(khaoz_test_metal_wait_present_buffer(owner));
            REQUIRE(khaoz_gpu_commands_clear_color(owner, next.list, &clear, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_commands_end(owner, next.list, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_submit(owner, next.list, nullptr, 0, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_device_frame_boundary(owner, nullptr) == KHAOZ_OK);
        }
    }

    TEST_CASE("MetalCocoaCaptureRefusesTheOrphanAndCopiesAfterRestore") {
        @autoreleasepool {
            auto* host = observed_window(false);
            const auto request = attached_request(host, false);
            window_device window;
            REQUIRE(khaoz_test_open_metal_window(&request, &window.owner, nullptr) == KHAOZ_OK);
            const auto owner = window.owner;
            const auto frame = read_frame(owner);
            const khaoz_gpu_presentation_config capture{
                sizeof(capture), KHAOZ_GPU_DESCRIPTOR_VERSION, KHAOZ_GPU_PRESENTATION_FIELD_CAPTURE, 0, 0, 0, 1};
            REQUIRE(khaoz_gpu_device_configure_presentation(owner, &capture, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_device_frame_boundary(owner, nullptr) == KHAOZ_OK);

            khaoz_gpu_texture_desc desc{};
            desc.size = sizeof(desc);
            desc.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
            desc.width = frame.width;
            desc.height = frame.height;
            desc.mip_levels = desc.array_layers = desc.sample_count = 1;
            desc.format = frame.format;
            desc.usage = KHAOZ_GPU_TEXTURE_STAGING;
            khaoz_gpu_handle target{};
            REQUIRE(khaoz_gpu_texture_create(owner, &desc, &target, nullptr) == KHAOZ_OK);
            const khaoz_gpu_color_clear_desc red{sizeof(red), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 1, 0, 0, 1};
            const auto list = begin_frame(owner, frame.framebuffer);
            REQUIRE(khaoz_gpu_commands_clear_color(owner, list, &red, nullptr) == KHAOZ_OK);
            khaoz_gpu_refusal refusal{};
            CHECK(khaoz_gpu_commands_copy_swapchain_color(owner, list, target, &refusal) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.reason == KHAOZ_GPU_REASON_SWAPCHAIN_NOT_COPYABLE);
            REQUIRE(khaoz_gpu_commands_end(owner, list, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_submit(owner, list, nullptr, 0, nullptr) == KHAOZ_OK);

            host.drawableVisible = YES;
            notify(host, NSWindowDidDeminiaturizeNotification);
            REQUIRE(khaoz_gpu_device_frame_boundary(owner, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_commands_begin(owner, list, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_commands_set_framebuffer(owner, list, frame.framebuffer, nullptr, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_commands_clear_color(owner, list, &red, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_commands_copy_swapchain_color(owner, list, target, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_commands_end(owner, list, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_submit(owner, list, nullptr, 0, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_device_frame_boundary(owner, nullptr) == KHAOZ_OK);
            khaoz_gpu_texture_mapping mapped{};
            REQUIRE(khaoz_gpu_texture_try_map(owner, target, 0, KHAOZ_GPU_MAP_READ, &mapped, nullptr) == KHAOZ_OK);
            const auto* pixel = static_cast<const uint8_t*>(mapped.data);
            REQUIRE(pixel != nullptr);
            CHECK(std::equal(pixel, pixel + 4, std::array<uint8_t, 4>{0, 0, 255, 255}.begin()));
            REQUIRE(khaoz_gpu_texture_unmap(owner, target, nullptr) == KHAOZ_OK);
            require_owner_close(window);
            [host close];
        }
    }

    TEST_CASE("MetalCocoaClosePreventsAWaitingWriterFromEnteringTheLayer") {
        @autoreleasepool {
            auto* layer = [UnavailableMetalLayer layer];
            layer.unavailable = YES;
            const auto request = window_request(layer);
            window_device window;
            REQUIRE(khaoz_test_open_metal_layer(&request, &window.owner, nullptr) == KHAOZ_OK);
            const auto owner = window.owner;
            const auto list = begin_frame(owner, read_frame(owner).framebuffer);
            const khaoz_gpu_color_clear_desc clear{sizeof(clear), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 1, 0, 1, 1};
            const auto result = khaoz_test_metal_close_before_drawable(owner, list, clear);
            REQUIRE(result.close == KHAOZ_OK);
            window.owner = 0;
            CHECK(result.write == KHAOZ_ERROR_STALE_HANDLE);
            CHECK(result.refusal.reason == KHAOZ_GPU_REASON_STALE);
            CHECK(result.refusal.subject == owner);
            CHECK(layer.acquireCalls == 0);
        }
    }

    TEST_CASE("MetalCocoaCloseRetiresTheLeaseWithNoHostCall") {
        @autoreleasepool {
            auto* layer = [CAMetalLayer layer];
            const auto request = window_request(layer);
            window_device window;
            REQUIRE(khaoz_test_open_metal_layer(&request, &window.owner, nullptr) == KHAOZ_OK);
            require_owner_close(window);
        }
    }

    TEST_CASE("MetalSplitRetryProtectsEachSubmittedPrefix") {
        @autoreleasepool {
            auto* layer = [UnavailableMetalLayer layer];
            const auto request = window_request(layer);
            window_device window;
            REQUIRE(khaoz_test_open_metal_layer(&request, &window.owner, nullptr) == KHAOZ_OK);
            const auto owner = window.owner;
            const auto frame = read_frame(owner);
            const khaoz_gpu_buffer_desc staging{sizeof(staging), KHAOZ_GPU_DESCRIPTOR_VERSION, 12,
                                                KHAOZ_GPU_BUFFER_STAGING};
            khaoz_gpu_handle source{}, target{}, list{};
            REQUIRE(khaoz_gpu_buffer_create(owner, &staging, &source, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_buffer_create(owner, &staging, &target, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_commands_create(owner, &list, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_commands_begin(owner, list, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_commands_set_framebuffer(owner, list, frame.framebuffer, nullptr, nullptr) == KHAOZ_OK);

            constexpr uint32_t value = 42;
            const khaoz_gpu_color_clear_desc clear{sizeof(clear), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 1, 0, 1, 1};
            REQUIRE(khaoz_gpu_commands_copy_buffer(owner, list, source, 0, target, 0, sizeof(value), nullptr) ==
                    KHAOZ_OK);
            const auto competing = begin_frame(owner, frame.framebuffer);
            std::latch entered(1), resume(1);
            auto* entered_gate = &entered;
            auto* resume_gate = &resume;
            layer.beforeAcquire = ^{
              entered_gate->count_down();
              resume_gate->wait();
            };
            khaoz_status competing_status{};
            std::jthread worker(
                [&] { competing_status = khaoz_gpu_commands_clear_color(owner, competing, &clear, nullptr); });
            entered.wait();
            khaoz_gpu_refusal refusal{};
            const auto refused = khaoz_gpu_commands_clear_color(owner, list, &clear, &refusal);
            resume.count_down();
            worker.join();

            REQUIRE(competing_status == KHAOZ_OK);
            REQUIRE(refused == KHAOZ_ERROR_UNSUPPORTED);
            CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_FRAME_UNAVAILABLE);
            CHECK(refusal.subject == frame.framebuffer);
            REQUIRE(khaoz_gpu_buffer_update(owner, source, 4, &value, sizeof(value), nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_commands_copy_buffer(owner, list, source, 4, target, 4, sizeof(value), nullptr) ==
                    KHAOZ_OK);
            REQUIRE(khaoz_gpu_commands_clear_color(owner, list, &clear, nullptr) == KHAOZ_OK);
            uint32_t done{};
            REQUIRE(khaoz_gpu_device_wait(owner, UINT64_MAX, &done, nullptr) == KHAOZ_OK);
            REQUIRE(done == 1);

            for (const uint32_t offset : {0u, 4u}) {
                CHECK(khaoz_gpu_buffer_update(owner, source, offset, &value, sizeof(value), &refusal) ==
                      KHAOZ_ERROR_FAULTED);
                CHECK(refusal.reason == KHAOZ_GPU_REASON_DEVICE_STATE);
                CHECK(refusal.subject == source);
                CHECK(refusal.binding == offset);
            }
            CHECK(khaoz_gpu_buffer_update(owner, source, 8, &value, sizeof(value), nullptr) == KHAOZ_OK);

            REQUIRE(khaoz_gpu_commands_end(owner, list, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_submit(owner, list, nullptr, 0, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_device_wait(owner, UINT64_MAX, &done, nullptr) == KHAOZ_OK);
            REQUIRE(done == 1);
            CHECK(khaoz_gpu_buffer_update(owner, source, 0, &value, sizeof(value), nullptr) == KHAOZ_OK);
            CHECK(khaoz_gpu_buffer_update(owner, source, 4, &value, sizeof(value), nullptr) == KHAOZ_OK);
        }
    }

    TEST_CASE("MetalRepeatedDrawAfterASplitIsListedForItsOwnSubmit") {
        @autoreleasepool {
            auto* layer = [UnavailableMetalLayer layer];
            const auto request = window_request(layer);
            window_device window;
            REQUIRE(khaoz_test_open_metal_layer(&request, &window.owner, nullptr) == KHAOZ_OK);
            const auto owner = window.owner;
            const auto frame = read_frame(owner);
            const auto pipeline = vertex_stream_pipeline(owner, frame);
            const khaoz_gpu_texture_desc image{sizeof(image), KHAOZ_GPU_DESCRIPTOR_VERSION,    4, 4, 1, 1,
                                               frame.format,  KHAOZ_GPU_TEXTURE_RENDER_TARGET, 1, 0};
            khaoz_gpu_handle color{}, offscreen{}, scales{};
            REQUIRE(khaoz_gpu_texture_create(owner, &image, &color, nullptr) == KHAOZ_OK);
            const khaoz_gpu_framebuffer_desc target{sizeof(target), KHAOZ_GPU_DESCRIPTOR_VERSION, &color, 1, 0};
            REQUIRE(khaoz_gpu_framebuffer_create(owner, &target, &offscreen, nullptr) == KHAOZ_OK);
            const khaoz_gpu_buffer_desc stream{sizeof(stream), KHAOZ_GPU_DESCRIPTOR_VERSION, 3 * sizeof(float),
                                               KHAOZ_GPU_BUFFER_VERTEX};
            REQUIRE(khaoz_gpu_buffer_create(owner, &stream, &scales, nullptr) == KHAOZ_OK);

            const auto list = begin_frame(owner, offscreen);
            REQUIRE(khaoz_gpu_commands_set_pipeline(owner, list, pipeline, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_commands_set_vertex_buffer(owner, list, scales, 0, 0, nullptr) == KHAOZ_OK);
            const khaoz_gpu_draw_desc draw{sizeof(draw), KHAOZ_GPU_DESCRIPTOR_VERSION, 3, 1, 0, 0};
            std::array<uintptr_t, 2> buffers{};
            for (auto& buffer : buffers) {
                REQUIRE(khaoz_gpu_commands_draw(owner, list, &draw, nullptr) == KHAOZ_OK);
                REQUIRE(khaoz_test_metal_recording_buffer(owner, list, &buffer, nullptr) == KHAOZ_OK);
                REQUIRE(khaoz_gpu_commands_set_framebuffer(owner, list, frame.framebuffer, nullptr, nullptr) ==
                        KHAOZ_OK);
            }
            // The swapchain draw submitted the work before it, so the submit of its own work needs the buffer listed
            // again.
            REQUIRE(buffers[0] != buffers[1]);
            REQUIRE(khaoz_gpu_commands_end(owner, list, nullptr) == KHAOZ_OK);

            void* mapped{};
            REQUIRE(khaoz_gpu_buffer_map(owner, scales, KHAOZ_GPU_MAP_READ, &mapped, nullptr) == KHAOZ_OK);
            khaoz_gpu_refusal refusal{};
            CHECK(khaoz_gpu_submit(owner, list, nullptr, 0, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.reason == KHAOZ_GPU_REASON_USED_WHILE_MAPPED);
            CHECK(refusal.subject == scales);
            REQUIRE(khaoz_gpu_buffer_unmap(owner, scales, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_submit(owner, list, nullptr, 0, nullptr) == KHAOZ_OK);
            uint32_t done{};
            REQUIRE(khaoz_gpu_device_wait(owner, UINT64_MAX, &done, nullptr) == KHAOZ_OK);
            CHECK(done == 1);
        }
    }

    TEST_CASE("MetalUniformWriteReachesAnOlderOpenList") {
        @autoreleasepool {
            auto* layer = [UnavailableMetalLayer layer];
            const auto request = window_request(layer);
            window_device window;
            REQUIRE(khaoz_test_open_metal_layer(&request, &window.owner, nullptr) == KHAOZ_OK);
            const auto owner = window.owner;
            constexpr uint32_t initial = 0x5ac31f08, updated = 0xe2740b96;
            const uniform_readback buffers(window, initial);
            const std::array lists{begin_list(owner), begin_list(owner)};
            REQUIRE(khaoz_gpu_buffer_update(owner, buffers.uniform, 0, &updated, sizeof(updated), nullptr) == KHAOZ_OK);
            for (uint32_t index = 0; index < lists.size(); ++index) {
                buffers.record(lists.at(index), index);
                REQUIRE(khaoz_gpu_commands_end(owner, lists.at(index), nullptr) == KHAOZ_OK);
                REQUIRE(khaoz_gpu_submit(owner, lists.at(index), nullptr, 0, nullptr) == KHAOZ_OK);
            }
            CHECK(buffers.read() == std::array{updated, updated});
        }
    }

    TEST_CASE("MetalUniformWriteRefusesBytesAnOlderPrefixHasRead") {
        @autoreleasepool {
            auto* layer = [UnavailableMetalLayer layer];
            const auto request = window_request(layer);
            window_device window;
            REQUIRE(khaoz_test_open_metal_layer(&request, &window.owner, nullptr) == KHAOZ_OK);
            const auto owner = window.owner;
            constexpr uint32_t initial = 0x5ac31f08, updated = 0xe2740b96;
            const uniform_readback buffers(window, initial);
            const auto older = begin_frame(owner, read_frame(owner).framebuffer);
            buffers.record(older, 0);
            const khaoz_gpu_color_clear_desc clear{sizeof(clear), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 1, 0, 1, 1};
            REQUIRE(khaoz_gpu_commands_clear_color(owner, older, &clear, nullptr) == KHAOZ_OK);
            uint32_t done{};
            REQUIRE(khaoz_gpu_device_wait(owner, UINT64_MAX, &done, nullptr) == KHAOZ_OK);
            REQUIRE(done == 1);

            const auto younger = begin_list(owner);
            khaoz_gpu_refusal refusal{};
            CHECK(khaoz_gpu_buffer_update(owner, buffers.uniform, 0, &updated, sizeof(updated), &refusal) ==
                  KHAOZ_ERROR_FAULTED);
            CHECK(refusal.reason == KHAOZ_GPU_REASON_DEVICE_STATE);
            CHECK(refusal.subject == buffers.uniform);
            buffers.record(younger, 1);
            for (const auto list : {older, younger}) {
                REQUIRE(khaoz_gpu_commands_end(owner, list, nullptr) == KHAOZ_OK);
                REQUIRE(khaoz_gpu_submit(owner, list, nullptr, 0, nullptr) == KHAOZ_OK);
            }
            CHECK(buffers.read() == std::array{initial, initial});
        }
    }

    TEST_CASE("MetalPresentationBindingDefersAcquisitionUntilAWrite") {
        @autoreleasepool {
            auto* layer = [UnavailableMetalLayer layer];
            const auto request = window_request(layer);
            window_device window;
            REQUIRE(khaoz_test_open_metal_layer(&request, &window.owner, nullptr) == KHAOZ_OK);
            const auto initial = read_frame(window.owner);
            REQUIRE(initial.framebuffer != 0);
            CHECK(initial.width == 32);
            CHECK(initial.height == 24);
            CHECK(initial.acquisitions == 0);
            khaoz::gpu::test::check_window_framebuffer(window.owner, initial);
            CHECK(read_frame(window.owner).acquisitions == 0);
            REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);

            khaoz_gpu_handle list{};
            REQUIRE(khaoz_gpu_commands_create(window.owner, &list, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_commands_begin(window.owner, list, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_commands_set_framebuffer(window.owner, list, initial.framebuffer, nullptr, nullptr) ==
                    KHAOZ_OK);
            CHECK(read_frame(window.owner).acquisitions == 0);
            CHECK(layer.acquireCalls == 0);
            khaoz_gpu_color_clear_desc clear{sizeof(clear), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 1, 0, 1, 1};
            clear.index = 1;
            khaoz_gpu_refusal refusal{};
            REQUIRE(khaoz_gpu_commands_clear_color(window.owner, list, &clear, &refusal) ==
                    KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.reason == KHAOZ_GPU_REASON_COLOR_ATTACHMENT_INDEX);
            CHECK(layer.acquireCalls == 0);
            clear.index = 0;
            REQUIRE(khaoz_gpu_commands_clear_color(window.owner, list, &clear, nullptr) == KHAOZ_OK);
            CHECK(read_frame(window.owner).acquisitions == 1);
            khaoz::gpu::test::check_window_framebuffer(window.owner, read_frame(window.owner));
            CHECK(layer.acquireCalls == 1);
            REQUIRE(khaoz_gpu_commands_end(window.owner, list, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_submit(window.owner, list, nullptr, 0, nullptr) == KHAOZ_OK);
            REQUIRE(khaoz_gpu_device_frame_boundary(window.owner, nullptr) == KHAOZ_OK);
            CHECK_FALSE(layer.queriedReceiptClass);
            const auto after = read_frame(window.owner);
            CHECK(after.framebuffer == initial.framebuffer);
            CHECK(after.acquisitions == 1);
            CHECK(after.image_submissions == 1);
            CHECK(after.presents == 1);

            khaoz_gpu_presentation_snapshot_v2 observation{};
            observation.legacy.size = sizeof(observation);
            observation.legacy.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
            REQUIRE(khaoz_gpu_device_read_presentation(window.owner, &observation.legacy, nullptr) == KHAOZ_OK);
            CHECK(observation.legacy.presents == 1);
            CHECK(observation.present_attempts == 1);
            CHECK(observation.present_result == 0);
            CHECK(observation.graphics_queue_family == UINT32_MAX);
            CHECK(observation.present_queue_family == UINT32_MAX);
            CHECK(observation.present_mode == UINT32_MAX);
        }
    }
}
} // namespace
