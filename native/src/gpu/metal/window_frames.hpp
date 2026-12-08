#pragma once

#include "cocoa_frame_drawable.hpp"
#include "cocoa_window_metrics.hpp"
#include "window_retirement.hpp"

#include <Metal/Metal.hpp>

namespace khaoz::metal {

class device;
struct framebuffer;
struct recording;

struct withdrawn_frame {
    NS::SharedPtr<MTL::Drawable> drawable;
    std::shared_ptr<const framebuffer> target;
};

struct captured_frame {
    std::shared_ptr<const framebuffer> target;
    uint64_t sequence;
    uint64_t drawable_id;

    void require_binding(const recording&) const;
    void retain_for_submit(recording&) const noexcept;
};

class window_frames {
  public:
    window_frames(std::unique_ptr<gpu::window_lease>, MTL::Device&, gpu::device_open_options, cocoa_frame_policy,
                  device_activity&);
    void publish(khaoz_gpu_handle owner);
    void configure(const khaoz_gpu_presentation_config&);
    bool configuration_pending() const;
    void apply_configuration(device&);
    void restore_host() { attachment_.restore_host(); }
    const char* detach_for_close() noexcept { return attachment_.detach_for_close(); }
    const char* finish_retirement(dispatch_time_t deadline) const noexcept { return retirement_.wait(deadline); }

    khaoz_gpu_handle framebuffer_token() const noexcept { return snapshot_.framebuffer; }
    bool is_framebuffer(khaoz_gpu_handle id) const noexcept { return id == framebuffer_token(); }
    bool split_enabled() const noexcept { return policy_.split; }
    bool has_target() const noexcept { return target_ != nullptr; }
    bool has_writer() const noexcept { return writer_.value != 0; }
    uint64_t sequence() const noexcept { return snapshot_.sequence; }
    khaoz_gpu_presentation_snapshot snapshot() const noexcept { return snapshot_; }
    std::shared_ptr<const present_receipt> latest_present() const noexcept { return latest_present_; }

    std::shared_ptr<const framebuffer> bind_target(const recording&) const noexcept;
    captured_frame require_copyable() const;
    void acquire(device&, recording&, khaoz_gpu_handle owner);
    void require_current(const recording&) const;
    void accept_writer(render_receipt writer) noexcept;
    void decorate_present_buffer(NS::SharedPtr<MTL::CommandBuffer>& commands) const;
    withdrawn_frame withdraw();
    void prepare_present(khaoz_gpu_handle owner, present_receipt&);
    void observe_retirement(MTL::Drawable&, MTL::CommandBuffer&, std::shared_ptr<present_receipt>);
    void publish_present(std::shared_ptr<present_receipt>);

  private:
    struct pixel_extent {
        uint32_t width;
        uint32_t height;
    };

    bool owns_layer_extent() const noexcept { return !attachment_.has_provider_layer() || policy_.fixture_owns_extent; }
    void bind_current(recording&) const noexcept;
    bool configuration_pending(cocoa_metrics_snapshot host) const noexcept;
    gpu::drawable_pixels requested_pixels(gpu::drawable_pixels host) const noexcept;

    cocoa_attachment attachment_;
    cocoa_window_metrics metrics_;
    const cocoa_frame_policy policy_;
    khaoz_gpu_presentation_snapshot snapshot_{};
    std::shared_ptr<framebuffer> metadata_;
    std::shared_ptr<const framebuffer> target_;
    std::shared_ptr<const framebuffer> orphan_;
    NS::SharedPtr<MTL::Drawable> drawable_;
    uint64_t drawable_id_{};
    gpu::drawable_pixels applied_host_{};
    std::optional<pixel_extent> extent_;
    bool awaiting_host_{};
    bool available_{};
    bool requested_vsync_{};
    bool framebuffer_only_{};
    render_receipt writer_;
    window_retirement retirement_;
    std::shared_ptr<present_receipt> latest_present_;
};

} // namespace khaoz::metal
