#include "gpu/dispatch.hpp"
#include "gpu/metal/cocoa_frame_drawable.hpp"
#include "gpu_registry_test_access.hpp"
#include "metal_window_fixture.hpp"

#import <AppKit/AppKit.h>
#import <QuartzCore/CAMetalLayer.h>
#import <QuartzCore/CATransaction.h>
#import <objc/runtime.h>

#include <doctest/doctest.h>

#include <bit>
#include <string_view>

@interface AttachmentTestView : NSView
@property(nonatomic) BOOL declinesLayer;
@property(nonatomic) BOOL declinesRollback;
@property(nonatomic) BOOL declinesRollbackOnce;
@property(nonatomic) BOOL declinesRedrawPolicyOnce;
@property(nonatomic) BOOL dropsLayerWhenHosting;
@property(nonatomic, strong) CALayer* replacementDuringRollback;
@end

@implementation AttachmentTestView
- (void)setLayer:(CALayer*)layer {
    if (layer == nil ? !self.declinesRollback : !self.declinesLayer)
        [super setLayer:layer];
}

- (void)setLayerContentsRedrawPolicy:(NSViewLayerContentsRedrawPolicy)policy {
    if (policy != NSViewLayerContentsRedrawNever && self.declinesRedrawPolicyOnce) {
        self.declinesRedrawPolicyOnce = NO;
        return;
    }
    [super setLayerContentsRedrawPolicy:policy];
}

- (void)setWantsLayer:(BOOL)wanted {
    if (!wanted && self.declinesRollbackOnce) {
        self.declinesRollbackOnce = NO;
        return;
    }
    if (wanted || !self.declinesRollback)
        [super setWantsLayer:wanted];
    if (wanted && self.dropsLayerWhenHosting)
        [super setLayer:nil];
    if (!wanted && self.replacementDuringRollback != nil) {
        self.layer = self.replacementDuringRollback;
        [super setWantsLayer:YES];
    }
}
@end

@interface DrawingTestView : AttachmentTestView
@property(nonatomic) BOOL drawn;
@end

@implementation DrawingTestView
- (void)drawRect:(NSRect)dirty {
    self.drawn = YES;
    [NSColor.blackColor setFill];
    NSRectFill(dirty);
}
@end

@interface LayerObserver : NSObject
@property(nonatomic) unsigned changes;
@end

@implementation LayerObserver
- (void)observeValueForKeyPath:(NSString*)path ofObject:(id)object change:(NSDictionary*)change context:(void*)context {
    ++self.changes;
}
@end

@interface LayerMakingTestView : AttachmentTestView
@property(nonatomic, strong) CALayer* madeLayer;
@end

@implementation LayerMakingTestView
- (CALayer*)makeBackingLayer {
    return self.madeLayer != nil ? self.madeLayer : [super makeBackingLayer];
}
@end

@interface AttachmentTestWindow : NSWindow
@property(nonatomic) BOOL reportsVisible;
@end

@implementation AttachmentTestWindow
- (BOOL)isVisible {
    return self.reportsVisible || [super isVisible];
}
- (NSWindowOcclusionState)occlusionState {
    return self.reportsVisible ? NSWindowOcclusionStateVisible : [super occlusionState];
}
@end

namespace {
using namespace khaoz::gpu;
using khaoz::metal::cocoa_attachment;

// AppKit never draws into a deferred window that stays hidden.
AttachmentTestWindow* hidden_window(NSView* view) {
    static_cast<void>([NSApplication sharedApplication]);
    auto* window = [[AttachmentTestWindow alloc] initWithContentRect:NSMakeRect(0, 0, 32, 24)
                                                           styleMask:NSWindowStyleMaskBorderless
                                                             backing:NSBackingStoreBuffered
                                                               defer:NO];
    REQUIRE((window != nil));
    window.releasedWhenClosed = NO;
    window.contentView = view;
    return window;
}

bool is_metal_layer(CALayer* layer) { return [layer isKindOfClass:[CAMetalLayer class]]; }

bool has_appkit_layer(NSView* view) {
    return view.layer != nil && view.layer.delegate == (id<CALayerDelegate>)view &&
           [view.layer class] == [[[NSView new] makeBackingLayer] class];
}

void back_with_appkit(NSWindow* window) {
    // An event pump may run no display pass, so request layer backing and a pass before relying on AppKit's layer.
    window.contentView.superview.wantsLayer = YES;
    while (auto* event = [NSApp nextEventMatchingMask:NSEventMaskAny
                                            untilDate:[NSDate distantPast]
                                               inMode:NSDefaultRunLoopMode
                                              dequeue:YES])
        [NSApp sendEvent:event];
    [window displayIfNeeded];
    // macOS 15 leaves a layer-backed view undrawn until the transaction commits.
    [CATransaction flush];
    REQUIRE(has_appkit_layer(window.contentView));
}

void render_and_present(khaoz_gpu_handle owner, khaoz_gpu_handle framebuffer) {
    khaoz_gpu_handle list{};
    REQUIRE(khaoz_gpu_commands_create(owner, &list, nullptr) == KHAOZ_OK);
    REQUIRE(khaoz_gpu_commands_begin(owner, list, nullptr) == KHAOZ_OK);
    REQUIRE(khaoz_gpu_commands_set_framebuffer(owner, list, framebuffer, nullptr, nullptr) == KHAOZ_OK);
    const khaoz_gpu_color_clear_desc clear{sizeof(clear), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 1, 0, 1, 1};
    REQUIRE(khaoz_gpu_commands_clear_color(owner, list, &clear, nullptr) == KHAOZ_OK);
    REQUIRE(khaoz_gpu_commands_end(owner, list, nullptr) == KHAOZ_OK);
    REQUIRE(khaoz_gpu_submit(owner, list, nullptr, 0, nullptr) == KHAOZ_OK);
    REQUIRE(khaoz_gpu_device_frame_boundary(owner, nullptr) == KHAOZ_OK);
}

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
            constexpr auto policy = NSViewLayerContentsRedrawDuringViewResize;
            state.view.layerContentsRedrawPolicy = policy;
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
            CHECK(state.view.layerContentsRedrawPolicy == policy);
        }
    }

    TEST_CASE("CocoaCustodyReplacesAppKitsLayerAndReturnsTheView") {
        @autoreleasepool {
            auto* view = [DrawingTestView new];
            auto* window = hidden_window(view);
            auto* child = [[NSView alloc] initWithFrame:NSMakeRect(4, 4, 8, 8)];
            [view addSubview:child];
            auto* hosting_child = [[NSView alloc] initWithFrame:NSMakeRect(16, 4, 8, 8)];
            auto* child_layer = [CALayer layer];
            hosting_child.layer = child_layer;
            hosting_child.wantsLayer = YES;
            [view addSubview:hosting_child];
            constexpr auto policy = NSViewLayerContentsRedrawDuringViewResize;
            view.layerContentsRedrawPolicy = policy;
            cocoa_host state{.view = view};
            NSArray<CALayer*>* observed = @[];
            auto* observer = [LayerObserver new];
            SUBCASE("the view has no layer yet") {
                REQUIRE((view.layer == nil));
                REQUIRE_FALSE(view.wantsLayer);
            }
            SUBCASE("AppKit backed the view with wantsLayer off") {
                back_with_appkit(window);
                REQUIRE_FALSE(view.wantsLayer);
            }
            SUBCASE("the host turned wantsLayer on") {
                view.wantsLayer = YES;
                back_with_appkit(window);
            }
            SUBCASE("the host observes AppKit's layer and its sublayers") {
                back_with_appkit(window);
                observed = [view.layer.sublayers arrayByAddingObject:view.layer];
            }
            REQUIRE((view.layer == nil || view.drawn));
            for (CALayer* layer in observed)
                [layer addObserver:observer forKeyPath:@"contentsScale" options:0 context:nullptr];
            const BOOL wanted = view.wantsLayer;
            for (unsigned attempt = 0; attempt < 2; ++attempt) {
                {
                    const cocoa_attachment attachment{lease_for(state)};
                    CHECK((__bridge void*)view.layer == attachment.layer());
                    CHECK(is_metal_layer(view.layer));
                    CHECK(view.wantsLayer);
                    [window displayIfNeeded];
                    CHECK((__bridge void*)view.layer == attachment.layer());
                }
                CHECK(view.wantsLayer == wanted);
                CHECK(state.released_with_wants_layer == wanted);
                CHECK_FALSE(is_metal_layer(state.released_with_layer));
                CHECK(view.layerContentsRedrawPolicy == policy);
                if (wanted)
                    CHECK(has_appkit_layer(view));
                back_with_appkit(window);
                CHECK(view.wantsLayer == wanted);
                CHECK(view.layerContentsRedrawPolicy == policy);
                CHECK((child.superview == view));
                CHECK(has_appkit_layer(child));
                CHECK((hosting_child.superview == view));
                CHECK((hosting_child.layer == child_layer));
                CHECK((child_layer.superlayer != nil));
            }
            for (CALayer* layer in observed) {
                observer.changes = 0;
                layer.contentsScale += 1;
                CHECK(observer.changes != 0);
                [layer removeObserver:observer forKeyPath:@"contentsScale"];
            }
            [window close];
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
            auto* supplied = [CALayer layer];
            NSView* other = nil;
            const auto delegate = [&] { return (id<CALayerDelegate>)view; };
            khaoz_gpu_refusal refusal{};
            std::string_view operation = "layer";
            SUBCASE("the view declines installation") {
                view.declinesLayer = YES;
                operation = "setLayer:";
            }
            SUBCASE("the view declines to give up AppKit's layer") {
                view.wantsLayer = YES;
                REQUIRE(has_appkit_layer(view));
                view.declinesLayer = YES;
                operation = "setLayer:";
            }
            SUBCASE("the view drops the layer when hosting starts") {
                view.dropsLayerWhenHosting = YES;
                operation = "setWantsLayer:";
            }
            SUBCASE("the view already hosts an incompatible layer") {
                view.layer = supplied;
                view.wantsLayer = YES;
            }
            SUBCASE("the host made the view its layer's delegate") {
                supplied.delegate = delegate();
                view.layer = supplied;
                view.wantsLayer = YES;
            }
            SUBCASE("the host made the view its layer's delegate and left wantsLayer off") {
                supplied.delegate = delegate();
                view.layer = supplied;
                REQUIRE_FALSE(view.wantsLayer);
            }
            SUBCASE("the host replaced AppKit's layer") {
                view.wantsLayer = YES;
                view.layer = supplied;
            }
            SUBCASE("the host replaced AppKit's layer and made the view its delegate") {
                view.wantsLayer = YES;
                supplied.delegate = delegate();
                view.layer = supplied;
            }
            SUBCASE("the host assigned a layer it took from AppKit's factory") {
                view.layer = [view makeBackingLayer];
                view.wantsLayer = YES;
                REQUIRE((view.layer.delegate != delegate()));
            }
            SUBCASE("the view class makes its own backing layer") {
                auto* maker = [LayerMakingTestView new];
                maker.madeLayer = supplied;
                view = maker;
                view.wantsLayer = YES;
                REQUIRE((view.layer == supplied));
                REQUIRE((view.layer.delegate == delegate()));
            }
            SUBCASE("the view class returns AppKit's layer from its own factory") {
                view = [LayerMakingTestView new];
                view.wantsLayer = YES;
                REQUIRE(has_appkit_layer(view));
            }
            SUBCASE("the host added a layer to AppKit's layer") {
                view.wantsLayer = YES;
                REQUIRE(has_appkit_layer(view));
                [view.layer addSublayer:supplied];
            }
            SUBCASE("the host added another view's layer to AppKit's layer") {
                view.wantsLayer = YES;
                other = [NSView new];
                other.wantsLayer = YES;
                REQUIRE(has_appkit_layer(view));
                REQUIRE(has_appkit_layer(other));
                [view.layer addSublayer:other.layer];
            }
            SUBCASE("the host added an OpenGL view's layer to AppKit's layer") {
                view.wantsLayer = YES;
                other = [objc_lookUpClass("NSOpenGLView") new];
                other.wantsLayer = YES;
                REQUIRE(has_appkit_layer(view));
                REQUIRE((other.layer != nil));
                [view.layer addSublayer:other.layer];
            }
            SUBCASE("the host added a layer it took from AppKit's factory to AppKit's layer") {
                view.wantsLayer = YES;
                REQUIRE(has_appkit_layer(view));
                [view.layer addSublayer:[view makeBackingLayer]];
            }
            SUBCASE("the host added an OpenGL layer to AppKit's layer") {
                view.wantsLayer = YES;
                REQUIRE(has_appkit_layer(view));
                supplied = [objc_lookUpClass("NSOpenGLLayer") layer];
                REQUIRE((supplied != nil));
                [view.layer addSublayer:supplied];
            }
            SUBCASE("the host set an OpenGL layer and made the view its delegate") {
                supplied = [objc_lookUpClass("NSOpenGLLayer") layer];
                REQUIRE((supplied != nil));
                supplied.delegate = delegate();
                view.layer = supplied;
                view.wantsLayer = YES;
            }
            SUBCASE("the host masked AppKit's layer") {
                view.wantsLayer = YES;
                REQUIRE(has_appkit_layer(view));
                view.layer.mask = supplied;
            }
            cocoa_host state{.view = view};
            auto* original = view.layer;
            auto* sublayers = original.sublayers;
            auto* mask = original.mask;
            const auto original_delegate = original.delegate;
            const BOOL wanted = view.wantsLayer;
            const auto policy = view.layerContentsRedrawPolicy;
            CHECK(call(&refusal, [&] { const cocoa_attachment attachment{lease_for(state)}; }) ==
                  KHAOZ_ERROR_UNSUPPORTED);
            CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_COCOA_LAYER_UNAVAILABLE);
            CHECK(refusal.actual_kind == KHAOZ_GPU_WINDOW_COCOA);
            CHECK(refusal.invalid_value == KHAOZ_GPU_BACKEND_METAL);
            REQUIRE(refusal.driver_call != nullptr);
            CHECK(std::string_view{refusal.driver_call} == operation);
            CHECK_FALSE(state.held);
            CHECK((view.layer == original));
            CHECK((view.layer.delegate == original_delegate));
            CHECK((view.layer.sublayers == sublayers || [view.layer.sublayers isEqualToArray:sublayers]));
            CHECK((view.layer.mask == mask));
            CHECK(view.wantsLayer == wanted);
            CHECK(view.layerContentsRedrawPolicy == policy);

            view.declinesLayer = view.dropsLayerWhenHosting = NO;
            if (operation == "layer") {
                view.wantsLayer = NO;
                view.layer = nil;
            }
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
            std::string_view refused_once;
            SUBCASE("restore the view before returning the lease") {}
            SUBCASE("restore a view whose layer AppKit made") {
                view.wantsLayer = YES;
                REQUIRE(has_appkit_layer(view));
            }
            const BOOL wanted = view.wantsLayer;
            SUBCASE("the view refuses to restore its backing state") { view.declinesRollback = YES; }
            SUBCASE("teardown keeps a refused restore as reported") {
                view.declinesRollbackOnce = YES;
                refused_once = "setWantsLayer:";
            }
            SUBCASE("the view refuses its earlier redraw policy") {
                view.declinesRedrawPolicyOnce = YES;
                refused_once = "setLayerContentsRedrawPolicy:";
            }
            const auto status = call(&refusal, [&] {
                token = khaoz::metal::admit_cocoa_window({.frames_in_flight = 2, .window_admission_only = true},
                                                         lease_for(state));
            });
            CHECK_FALSE(state.held);
            if (!refused_once.empty()) {
                CHECK(status == KHAOZ_ERROR_UNSUPPORTED);
                CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_COCOA_LAYER_UNAVAILABLE);
                REQUIRE(refusal.driver_call != nullptr);
                CHECK(std::string_view{refusal.driver_call} == refused_once);
                CHECK(state.released_with_wants_layer == (refused_once == "setWantsLayer:"));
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
                CHECK((wanted ? has_appkit_layer(view) : state.released_with_layer == nil));
                CHECK(state.released_with_wants_layer == wanted);
            }
        }
    }

    TEST_CASE("CocoaWindowedExportCreatesAndRecreatesADeviceOnTheSameHost") {
        @autoreleasepool {
            auto* view = [AttachmentTestView new];
            auto* window = hidden_window(view);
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
            bool duplicate = false;
            bool pending_close = false;
            bool replaced_view = false;
            bool backed = false;
            SUBCASE("sequential opens") {}
            SUBCASE("AppKit's layer is in place before each open with wantsLayer off") { backed = true; }
            SUBCASE("AppKit's layer is in place before each open with wantsLayer on") {
                view.wantsLayer = YES;
                backed = true;
            }
            SUBCASE("a second live device cannot adopt the installed layer") { duplicate = true; }
            SUBCASE("a pending close keeps presentation custody") { duplicate = pending_close = true; }
            SUBCASE("swapping the content view does not release window custody") { duplicate = replaced_view = true; }
            const BOOL wanted = view.wantsLayer;
            window.reportsVisible = backed;
            khaoz_gpu_handle previous{};
            for (unsigned attempt = 0; attempt < 2; ++attempt) {
                if (backed)
                    back_with_appkit(window);
                khaoz_gpu_handle token{};
                REQUIRE(khaoz_gpu_device_create_windowed(&request, &token, nullptr) == KHAOZ_OK);
                CHECK(token != 0);
                CHECK(token != previous);
                CHECK(is_metal_layer(view.layer));
                khaoz_gpu_presentation_snapshot snapshot{};
                snapshot.size = sizeof(snapshot);
                snapshot.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
                REQUIRE(khaoz_gpu_device_read_presentation(token, &snapshot, nullptr) == KHAOZ_OK);
                CHECK(snapshot.framebuffer != 0);
                CHECK(snapshot.acquisitions == 0);
                if (backed) {
                    render_and_present(token, snapshot.framebuffer);
                    REQUIRE(khaoz_gpu_device_read_presentation(token, &snapshot, nullptr) == KHAOZ_OK);
                    CHECK(snapshot.acquisitions == 1);
                    CHECK(snapshot.presents == 1);
                }
                if (duplicate && attempt == 0) {
                    auto* original_layer = view.layer;
                    if (pending_close) {
                        view.declinesRollback = YES;
                        khaoz_gpu_refusal close{};
                        REQUIRE(khaoz_gpu_device_destroy(token, &close) == KHAOZ_ERROR_FAULTED);
                        CHECK(close.reason == KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE);
                    }
                    auto* other_view = [NSView new];
                    if (replaced_view)
                        window.contentView = other_view;
                    khaoz_gpu_handle second = 1;
                    khaoz_gpu_refusal refused{};
                    const auto status = khaoz_gpu_device_create_windowed(&request, &second, &refused);
                    CHECK(status == KHAOZ_ERROR_INVALID_ARGUMENT);
                    CHECK(second == 0);
                    CHECK(refused.reason == KHAOZ_GPU_REASON_WINDOW_COCOA_PRESENTATION_IN_USE);
                    CHECK(refused.actual_kind == KHAOZ_GPU_WINDOW_COCOA);
                    CHECK(refused.invalid_value == KHAOZ_GPU_BACKEND_METAL);
                    CHECK((view.layer == original_layer));
                    CHECK((other_view.layer == nil));
                    if (status == KHAOZ_OK)
                        CHECK(khaoz_gpu_device_destroy(second, nullptr) == KHAOZ_OK);
                    if (replaced_view)
                        window.contentView = view;
                    view.declinesRollback = NO;
                }
                REQUIRE(khaoz_gpu_device_destroy(token, nullptr) == KHAOZ_OK);
                CHECK((window.contentView == view));
                CHECK((backed ? !is_metal_layer(view.layer) : view.layer == nil));
                CHECK(view.wantsLayer == wanted);
                previous = token;
            }
            [window close];
        }
    }

    TEST_CASE("CocoaCloseRetriesMandatoryCleanupWithoutReleasingTheLease") {
        @autoreleasepool {
            auto* view = [AttachmentTestView new];
            cocoa_host host{.view = view};
            auto policy = view.layerContentsRedrawPolicy;
            khaoz_gpu_device_desc settings{};
            const auto open = [&] {
                return khaoz::metal::open_cocoa_frame_device(settings, {.frames_in_flight = 2}, lease_for(host));
            };
            const auto token = open();
            bool registry_failure = false;
            bool device_loss = false;
            bool replacement = false;
            bool host_removed = false;
            bool pending_hosting_restore = false;
            bool backed_before_retry = false;
            bool redraw_refused = false;
            CALayer* reentrant_replacement = nil;
            SUBCASE("the view refuses to detach") { view.declinesRollback = YES; }
            SUBCASE("the host replaced the attachment") {
                view.layer = [CALayer layer];
                replacement = true;
            }
            SUBCASE("the host removed the attachment and kept layer hosting enabled") {
                view.layer = nil;
                REQUIRE((view.layer == nil));
                REQUIRE(view.wantsLayer);
                host_removed = true;
            }
            SUBCASE("the host changed the redraw policy while the device was open") {
                REQUIRE(policy != NSViewLayerContentsRedrawDuringViewResize);
                policy = NSViewLayerContentsRedrawDuringViewResize;
                view.layerContentsRedrawPolicy = policy;
            }
            SUBCASE("the host installs its own layer from the hosting setter") {
                reentrant_replacement = [CALayer layer];
                view.replacementDuringRollback = reentrant_replacement;
            }
            SUBCASE("the hosting setter refuses once after which restoration can finish") {
                pending_hosting_restore = true;
                view.declinesRollbackOnce = YES;
            }
            SUBCASE("AppKit backs the view again before the hosting setter is retried") {
                pending_hosting_restore = backed_before_retry = true;
                view.declinesRollbackOnce = YES;
            }
            SUBCASE("the redraw policy setter refuses once after the view is given back") {
                REQUIRE(policy != NSViewLayerContentsRedrawNever);
                redraw_refused = view.declinesRedrawPolicyOnce = YES;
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
            if (registry_failure || view.declinesRollback || pending_hosting_restore || redraw_refused) {
                CHECK(close == KHAOZ_ERROR_FAULTED);
                CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE);
                CHECK(refusal.subject == token);
                CHECK(refusal.actual_kind == KHAOZ_GPU_WINDOW_COCOA);
                CHECK(refusal.driver_result == (device_loss ? 7 : 0));
                REQUIRE(refusal.driver_call != nullptr);
                const auto* operation = registry_failure ? "detach_device" : "setLayer:";
                if (pending_hosting_restore)
                    operation = "setWantsLayer:";
                if (redraw_refused)
                    operation = "setLayerContentsRedrawPolicy:";
                CHECK(std::string_view{refusal.driver_call} == operation);
                if (pending_hosting_restore) {
                    CHECK((view.layer == nil));
                    CHECK(view.wantsLayer);
                }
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
            if (backed_before_retry) {
                view.wantsLayer = NO;
                view.wantsLayer = YES;
                REQUIRE(has_appkit_layer(view));
            }
            if (retry) {
                const auto closed = khaoz_gpu_device_destroy(token, &refusal);
                CHECK(closed == (device_loss ? KHAOZ_ERROR_FAULTED : KHAOZ_OK));
                if (device_loss)
                    CHECK(refusal.reason == KHAOZ_GPU_REASON_DEVICE_LOST);
            }
            CHECK_FALSE(host.held);
            CHECK(host.released_on_main);
            auto* expected_layer = replacement ? installed : reentrant_replacement;
            const bool keeps_hosting = host_removed || expected_layer != nil;
            CHECK((view.layer == expected_layer));
            CHECK((host.released_with_layer == expected_layer));
            CHECK(view.wantsLayer == keeps_hosting);
            CHECK(host.released_with_wants_layer == keeps_hosting);
            if (expected_layer == nil)
                CHECK(view.layerContentsRedrawPolicy == policy);
            view.replacementDuringRollback = nil;
            if (keeps_hosting) {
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
