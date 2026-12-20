#include "cocoa_frame_drawable.hpp"

#import <AppKit/AppKit.h>
#import <QuartzCore/CAMetalLayer.h>
#import <objc/runtime.h>

#include <pthread.h>

#include <bit>
#include <exception>
#include <utility>

namespace khaoz::metal {
namespace {

constexpr gpu::window_refusal_context cocoa{KHAOZ_GPU_WINDOW_COCOA, KHAOZ_GPU_BACKEND_METAL};

bool is_kind(__unsafe_unretained id object, Class expected) {
    for (Class current = object_getClass(object); current != Nil; current = class_getSuperclass(current)) {
        if (current == expected)
            return true;
    }
    return false;
}

[[noreturn]] void refuse_layer(const char* message, const char* operation) {
    gpu::refuse_window(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_WINDOW_COCOA_LAYER_UNAVAILABLE, message, cocoa,
                       operation);
}

char presentation_custody_key;

void claim_presentation(void*& custody, id target) {
    if (objc_getAssociatedObject(target, &presentation_custody_key) != nil)
        gpu::refuse_window(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_WINDOW_COCOA_PRESENTATION_IN_USE,
                           "The Cocoa presentation target already belongs to a GPU device", cocoa);
    objc_setAssociatedObject(target, &presentation_custody_key, @YES, OBJC_ASSOCIATION_RETAIN_NONATOMIC);
    custody = (__bridge_retained void*)target;
}

void release_presentation(void* custody) {
    if (custody != nullptr)
        objc_setAssociatedObject((__bridge_transfer id)custody, &presentation_custody_key, nil,
                                 OBJC_ASSOCIATION_RETAIN_NONATOMIC);
}

NSWindow* borrowed_cocoa_window(const gpu::window_host& host) {
    auto* __unsafe_unretained window = (__bridge NSWindow*)std::bit_cast<void*>(static_cast<uintptr_t>(host.window));
    if (!is_kind(window, [NSWindow class]))
        gpu::refuse_window(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_WINDOW_HANDLES,
                           "The Cocoa handle must identify an NSWindow", cocoa);
    return window;
}

} // namespace

bool on_cocoa_main_thread() noexcept { return pthread_main_np() != 0; }

void require_cocoa_main_thread() {
    if (!on_cocoa_main_thread())
        gpu::refuse_window(KHAOZ_ERROR_WRONG_OWNER, KHAOZ_GPU_REASON_WINDOW_THREAD,
                           "Cocoa presentation requires the AppKit main thread", cocoa);
}

void configure_cocoa_drawable_layer(void* handle, MTL::Device& adapter, std::optional<gpu::drawable_pixels> extent,
                                    uint32_t count, bool vsync, bool framebuffer_only) {
    require_cocoa_main_thread();
    @autoreleasepool {
        auto* layer = (__bridge CAMetalLayer*)handle;
        layer.device = (__bridge id<MTLDevice>)&adapter;
        layer.pixelFormat = MTLPixelFormatBGRA8Unorm;
        update_cocoa_drawable_layer(handle, {extent, vsync, framebuffer_only});
        layer.maximumDrawableCount = count;
        layer.allowsNextDrawableTimeout = YES;
    }
}

void update_cocoa_drawable_layer(void* handle, const cocoa_layer_update& update) {
    require_cocoa_main_thread();
    @autoreleasepool {
        auto* layer = (__bridge CAMetalLayer*)handle;
        if (const auto& extent = update.extent) {
            if (layer.contentsScale != extent->backing_scale)
                layer.contentsScale = extent->backing_scale;
            layer.drawableSize = CGSizeMake(extent->width, extent->height);
        }
        if (update.vsync)
            layer.displaySyncEnabled = *update.vsync;
        if (update.framebuffer_only)
            layer.framebufferOnly = *update.framebuffer_only;
    }
}

drawable_image next_cocoa_drawable(void* handle) {
    @autoreleasepool {
        auto* layer = (__bridge CAMetalLayer*)handle;
        id<CAMetalDrawable> drawable = [layer nextDrawable];
        if (drawable == nil)
            return {};
        return {NS::RetainPtr((__bridge MTL::Drawable*)drawable),
                NS::RetainPtr((__bridge MTL::Texture*)drawable.texture)};
    }
}

gpu::cocoa_window_target borrowed_cocoa_target(const gpu::window_host& host) {
    require_cocoa_main_thread();
    auto* view = borrowed_cocoa_window(host).contentView;
    if (view == nil)
        gpu::refuse_window(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_WINDOW_COCOA_VIEW_MISSING,
                           "The Cocoa window has no content view", cocoa, "contentView");
    return {gpu::cocoa_target_kind::content_view, (__bridge void*)view};
}

cocoa_attachment::cocoa_attachment(std::unique_ptr<gpu::window_lease> lease) : cocoa_attachment() {
    require_cocoa_main_thread();
    lease_ = std::move(lease);
    @autoreleasepool {
        const auto& host = lease_->host();
        if (host.cocoa == borrowed_cocoa_target)
            claim_presentation(window_, borrowed_cocoa_window(host));
        const auto target = lease_->cocoa_target();
        if (target.kind == gpu::cocoa_target_kind::metal_layer) {
            auto* __unsafe_unretained layer = (__bridge CAMetalLayer*)target.target;
            if (!is_kind(layer, [CAMetalLayer class]))
                refuse_layer("The provider target must identify a CAMetalLayer", "cocoa_target");
            claim_presentation(layer_, layer);
            return;
        }

        auto* __unsafe_unretained view = (__bridge NSView*)target.target;
        if (!is_kind(view, [NSView class]))
            gpu::refuse_window(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_WINDOW_COCOA_VIEW_MISSING,
                               "The Cocoa lease has no content view", cocoa, "cocoa_target");
        claim_presentation(view_, view);
        auto* existing = view.layer;
        if (existing != nil) {
            if (!is_kind(existing, [CAMetalLayer class]))
                refuse_layer("The Cocoa view already has an incompatible backing layer", "layer");
            claim_presentation(layer_, existing);
            return;
        }

        wanted_layer_ = view.wantsLayer;
        auto* layer = [CAMetalLayer new];
        if (layer == nil)
            refuse_layer("The Cocoa view could not allocate a CAMetalLayer", "CAMetalLayer.new");
        claim_presentation(layer_, layer);
        installed_ = true;
        try {
            // AppKit requires the layer before wantsLayer when the view hosts a caller-supplied layer.
            view.layer = layer;
            if (view.layer != layer)
                refuse_layer("The Cocoa view declined the CAMetalLayer", "setLayer:");
            view.wantsLayer = YES;
            if (view.layer != layer || !view.wantsLayer)
                refuse_layer("The Cocoa view did not host the CAMetalLayer", "setWantsLayer:");
        } catch (...) {
            restore_host();
            throw;
        }
    }
}

cocoa_attachment::~cocoa_attachment() {
    if (window_ == nullptr && view_ == nullptr && layer_ == nullptr)
        return;
    if (pthread_main_np() == 0)
        std::terminate();
    @autoreleasepool {
        // A checked restore already reported the host's final state, so teardown must not change it.
        if (!restore_checked_)
            static_cast<void>(rollback_operation());
        lease_.reset();
        release_presentation(layer_);
        release_presentation(view_);
        release_presentation(window_);
    }
}

const char* cocoa_attachment::rollback_operation(bool allow_replacement) noexcept {
    if (!installed_)
        return nullptr;
    @autoreleasepool {
        auto* view = (__bridge NSView*)view_;
        auto* layer = (__bridge CAMetalLayer*)layer_;
        const auto relinquish = [&](CALayer* current) -> const char* {
            if (!allow_replacement && current != nil)
                return "setLayer:";
            installed_ = false;
            return nullptr;
        };
        auto* current = view.layer;
        if (current != layer && !(current == nil && hosting_restore_pending_))
            return relinquish(current);
        if (view.wantsLayer != wanted_layer_) {
            view.wantsLayer = wanted_layer_;
            current = view.layer;
            if (current != nil && current != layer)
                return relinquish(current);
        }
        if (current == layer) {
            view.layer = nil;
            current = view.layer;
            if (current == layer)
                return "setLayer:";
            if (current != nil)
                return relinquish(current);
        }
        hosting_restore_pending_ = view.wantsLayer != wanted_layer_;
        if (hosting_restore_pending_)
            return "setWantsLayer:";
        installed_ = false;
        return nullptr;
    }
}

void cocoa_attachment::restore_host() {
    require_cocoa_main_thread();
    restore_checked_ = true;
    if (const char* operation = rollback_operation())
        refuse_layer("The Cocoa view did not restore its backing state", operation);
}

const char* cocoa_attachment::detach_for_close() noexcept {
    const auto* operation = rollback_operation(true);
    restore_checked_ = operation == nullptr;
    return operation;
}

void require_cocoa_frame_count(uint32_t frames) {
    if (frames < 2 || frames > 3)
        gpu::refuse_window(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT,
                           "Cocoa presentation requires two or three frames in flight", cocoa);
}

khaoz_gpu_handle admit_cocoa_window(gpu::device_open_options options, std::unique_ptr<gpu::window_lease> lease) {
    require_cocoa_main_thread();
    require_cocoa_frame_count(options.frames_in_flight);
    cocoa_attachment attachment{std::move(lease)};
    attachment.restore_host();
    return 0;
}

} // namespace khaoz::metal
