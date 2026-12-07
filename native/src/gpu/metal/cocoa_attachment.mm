#include "cocoa_attachment.hpp"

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

void require_main_thread() {
    if (pthread_main_np() == 0)
        gpu::refuse_window(KHAOZ_ERROR_WRONG_OWNER, KHAOZ_GPU_REASON_WINDOW_THREAD,
                           "Cocoa admission requires the AppKit main thread", cocoa);
}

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

} // namespace

gpu::cocoa_window_target borrowed_cocoa_target(const gpu::window_host& host) {
    require_main_thread();
    auto* __unsafe_unretained window = (__bridge NSWindow*)std::bit_cast<void*>(static_cast<uintptr_t>(host.window));
    if (!is_kind(window, [NSWindow class]))
        gpu::refuse_window(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_WINDOW_HANDLES,
                           "The Cocoa handle must identify an NSWindow", cocoa);
    auto* view = window.contentView;
    if (view == nil)
        gpu::refuse_window(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_WINDOW_COCOA_VIEW_MISSING,
                           "The Cocoa window has no content view", cocoa, "contentView");
    return {gpu::cocoa_target_kind::content_view, (__bridge void*)view};
}

cocoa_attachment::cocoa_attachment(std::unique_ptr<gpu::window_lease> lease) : cocoa_attachment() {
    require_main_thread();
    lease_ = std::move(lease);
    @autoreleasepool {
        const auto target = lease_->cocoa_target();
        if (target.kind == gpu::cocoa_target_kind::metal_layer) {
            auto* __unsafe_unretained layer = (__bridge CAMetalLayer*)target.target;
            if (!is_kind(layer, [CAMetalLayer class]))
                refuse_layer("The provider target must identify a CAMetalLayer", "cocoa_target");
            layer_ = (__bridge_retained void*)layer;
            return;
        }

        auto* __unsafe_unretained view = (__bridge NSView*)target.target;
        if (!is_kind(view, [NSView class]))
            gpu::refuse_window(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_WINDOW_COCOA_VIEW_MISSING,
                               "The Cocoa lease has no content view", cocoa, "cocoa_target");
        view_ = (__bridge_retained void*)view;
        auto* existing = view.layer;
        if (existing != nil) {
            if (!is_kind(existing, [CAMetalLayer class]))
                refuse_layer("The Cocoa view already has an incompatible backing layer", "layer");
            layer_ = (__bridge_retained void*)existing;
            return;
        }

        wanted_layer_ = view.wantsLayer;
        auto* layer = [CAMetalLayer new];
        if (layer == nil)
            refuse_layer("The Cocoa view could not allocate a CAMetalLayer", "CAMetalLayer.new");
        layer_ = (__bridge_retained void*)layer;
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
    if (view_ == nullptr && layer_ == nullptr)
        return;
    if (pthread_main_np() == 0)
        std::terminate();
    @autoreleasepool {
        // A checked restore already reported the host's final state, so teardown must not change it.
        if (!restore_checked_)
            static_cast<void>(rollback_operation());
        static_cast<void>((__bridge_transfer CAMetalLayer*)layer_);
        static_cast<void>((__bridge_transfer NSView*)view_);
    }
}

const char* cocoa_attachment::rollback_operation() noexcept {
    if (!installed_)
        return nullptr;
    @autoreleasepool {
        auto* view = (__bridge NSView*)view_;
        auto* layer = (__bridge CAMetalLayer*)layer_;
        auto* current = view.layer;
        if (current != nil && current != layer)
            return "setLayer:";
        if (view.wantsLayer != wanted_layer_)
            view.wantsLayer = wanted_layer_;
        if (view.layer == layer)
            view.layer = nil;
        if (view.layer != nil)
            return "setLayer:";
        if (view.wantsLayer != wanted_layer_)
            return "setWantsLayer:";
        installed_ = false;
        return nullptr;
    }
}

void cocoa_attachment::restore_host() {
    require_main_thread();
    restore_checked_ = true;
    if (const char* operation = rollback_operation())
        refuse_layer("The Cocoa view did not restore its backing state", operation);
}

khaoz_gpu_handle admit_cocoa_window(gpu::device_open_options options, std::unique_ptr<gpu::window_lease> lease) {
    require_main_thread();
    if (options.frames_in_flight < 2 || options.frames_in_flight > 3)
        gpu::refuse_window(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT,
                           "Cocoa presentation requires two or three frames in flight", cocoa);

    cocoa_attachment attachment{std::move(lease)};
    attachment.restore_host();
    if (!options.window_admission_only)
        gpu::refuse_window(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_WINDOW_PRESENTATION_UNAVAILABLE,
                           "The Metal candidate can admit the Cocoa host but cannot open a swapchain yet", cocoa);
    return 0;
}

} // namespace khaoz::metal
