#pragma once

#include "cocoa_attachment.hpp"
#include "cocoa_fullscreen_entry.hpp"
#include "drawable_release.hpp"

#include <Metal/Metal.hpp>

#include <optional>

namespace khaoz::metal {

struct cocoa_frame_policy {
    bool split{true};
    bool framebuffer_only{true};
    bool fixture_owns_extent{};
    NS::SharedPtr<MTL::CommandBuffer> (*decorate_present_buffer)(void*, MTL::CommandBuffer&){};
    void (*observe_retirement)(void*, MTL::CommandBuffer&, const std::shared_ptr<drawable_release>&){};
    cocoa_metrics_clock metrics_clock{};
};

struct drawable_image {
    NS::SharedPtr<MTL::Drawable> drawable;
    NS::SharedPtr<MTL::Texture> texture;
};

bool on_cocoa_main_thread() noexcept;
void require_cocoa_main_thread();
void require_cocoa_frame_count(uint32_t frames);
void configure_cocoa_drawable_layer(void* layer, MTL::Device&, std::optional<gpu::drawable_pixels>, uint32_t count,
                                    bool vsync, bool framebuffer_only);
struct cocoa_layer_update {
    std::optional<gpu::drawable_pixels> extent;
    std::optional<bool> vsync;
    std::optional<bool> framebuffer_only;
};
void update_cocoa_drawable_layer(void* layer, const cocoa_layer_update&);
drawable_image next_cocoa_drawable(void* layer);
void observe_cocoa_drawable_release(MTL::Drawable&, std::shared_ptr<drawable_release>);

khaoz_gpu_handle open_cocoa_frame_device(const khaoz_gpu_device_desc&, gpu::device_open_options,
                                         std::unique_ptr<gpu::window_lease>, cocoa_frame_policy = {});

} // namespace khaoz::metal
