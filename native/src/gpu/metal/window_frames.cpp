#include "window_frames.hpp"

#include "device.hpp"

#include <algorithm>
#include <utility>

namespace khaoz::metal {
namespace {

khaoz_gpu_texture_desc target_desc(gpu::drawable_pixels pixels) {
    khaoz_gpu_texture_desc desc{};
    desc.size = sizeof(desc);
    desc.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    desc.width = pixels.width;
    desc.height = pixels.height;
    desc.mip_levels = desc.array_layers = desc.sample_count = 1;
    desc.format = KHAOZ_GPU_FORMAT_BGRA8_UNORM;
    desc.usage = KHAOZ_GPU_TEXTURE_RENDER_TARGET;
    return desc;
}

std::shared_ptr<framebuffer> frame_target(gpu::drawable_pixels pixels, std::shared_ptr<texture> image) {
    auto result = std::make_shared<framebuffer>();
    result->width = pixels.width;
    result->height = pixels.height;
    result->samples = 1;
    result->presentation_metadata = !image;
    if (!image)
        image = std::make_shared<texture>(target_desc(pixels), NS::SharedPtr<MTL::Texture>{});
    result->colors.push_back(std::move(image));
    return result;
}

void require_extent(gpu::drawable_pixels pixels) {
    if (pixels.width > texture_extent_limit || pixels.height > texture_extent_limit)
        gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT,
                    "The Cocoa drawable extent exceeds the Metal texture limit");
}

gpu::drawable_pixels layer_extent(gpu::drawable_pixels pixels) {
    require_extent(pixels);
    pixels.available = pixels.available && pixels.width != 0 && pixels.height != 0;
    pixels.width = std::max(1u, pixels.width);
    pixels.height = std::max(1u, pixels.height);
    return pixels;
}

[[noreturn]] void unavailable(khaoz_gpu_handle framebuffer) {
    gpu::refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_WINDOW_FRAME_UNAVAILABLE,
                "The Metal presentation framebuffer is acquiring or updating its drawable", framebuffer);
}

} // namespace

window_frames::window_frames(std::unique_ptr<gpu::window_lease> lease, MTL::Device& adapter,
                             gpu::device_open_options options, cocoa_frame_policy policy, device_activity& activity)
    : attachment_(std::move(lease)),
      metrics_(attachment_.content_view(), attachment_.lease().drawable(), activity, policy.metrics_clock),
      policy_(policy), requested_vsync_(options.window_vsync), framebuffer_only_(policy.framebuffer_only) {
    try {
        const auto opened = metrics_.snapshot();
        applied_host_ = opened.pixels;
        const auto pixels = layer_extent(applied_host_);
        awaiting_host_ = opened.dirty;
        if (!awaiting_host_)
            extent_ = {applied_host_.width, applied_host_.height};
        available_ = pixels.available;
        metadata_ = frame_target(pixels, {});
        const auto extent = owns_layer_extent() ? std::optional{pixels} : std::nullopt;
        configure_cocoa_drawable_layer(attachment_.layer(), adapter, extent, options.frames_in_flight, requested_vsync_,
                                       policy_.framebuffer_only);
        snapshot_.size = sizeof(snapshot_);
        snapshot_.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        snapshot_.width = pixels.width;
        snapshot_.height = pixels.height;
        snapshot_.format = KHAOZ_GPU_FORMAT_BGRA8_UNORM;
        snapshot_.sequence = 1;
        snapshot_.generation = 1;
        snapshot_.flags = KHAOZ_GPU_PRESENTATION_CAPTURE_SUPPORTED;
        if (!framebuffer_only_)
            snapshot_.flags |= KHAOZ_GPU_PRESENTATION_CAPTURE_REQUESTED;
        if (options.window_vsync)
            snapshot_.flags |= KHAOZ_GPU_PRESENTATION_VSYNC;
    } catch (...) {
        attachment_.restore_host();
        throw;
    }
}

void window_frames::publish(khaoz_gpu_handle owner) {
    snapshot_.framebuffer = gpu::registry().add(owner, KHAOZ_GPU_KIND_FRAMEBUFFER, metadata_);
}

void window_frames::configure(const khaoz_gpu_presentation_config& config) {
    if ((config.fields & KHAOZ_GPU_PRESENTATION_FIELD_EXTENT) != 0) {
        require_extent({config.width, config.height, false, 0});
        extent_ = {config.width, config.height};
    }
    if ((config.fields & KHAOZ_GPU_PRESENTATION_FIELD_VSYNC) != 0)
        requested_vsync_ = config.vsync != 0;
    if ((config.fields & KHAOZ_GPU_PRESENTATION_FIELD_CAPTURE) != 0) {
        snapshot_.flags &= ~gpu::abi_u32(KHAOZ_GPU_PRESENTATION_CAPTURE_REQUESTED);
        if (config.capture != 0)
            snapshot_.flags |= KHAOZ_GPU_PRESENTATION_CAPTURE_REQUESTED;
    }
}

gpu::drawable_pixels window_frames::requested_pixels(gpu::drawable_pixels host) const noexcept {
    if (extent_) {
        host.width = extent_->width;
        host.height = extent_->height;
    }
    host.available = host.available && host.width != 0 && host.height != 0;
    return host;
}

bool window_frames::configuration_pending() const { return configuration_pending(metrics_.snapshot()); }

bool window_frames::configuration_pending(cocoa_metrics_snapshot host) const noexcept {
    if (host.dirty || awaiting_host_)
        return true;
    const auto pixels = requested_pixels(host.pixels);
    return pixels.sequence != applied_host_.sequence || pixels.available != available_ ||
           std::max(1u, pixels.width) != snapshot_.width || std::max(1u, pixels.height) != snapshot_.height ||
           requested_vsync_ != ((snapshot_.flags & KHAOZ_GPU_PRESENTATION_VSYNC) != 0) ||
           framebuffer_only_ == ((snapshot_.flags & KHAOZ_GPU_PRESENTATION_CAPTURE_REQUESTED) != 0);
}

void window_frames::apply_configuration(device& device) {
    metrics_.refresh(attachment_.lease());
    const auto published = metrics_.snapshot();
    gpu::drawable_pixels host{};
    gpu::drawable_pixels pixels{};
    const bool settled = !published.dirty;
    bool resized{};
    bool rescaled{};
    cocoa_layer_update update{};
    {
        const std::lock_guard lock(device.state());
        host = settled ? published.pixels : applied_host_;
        pixels = layer_extent(requested_pixels(host));
        if (settled && !extent_)
            extent_ = {host.width, host.height};
        resized = pixels.width != snapshot_.width || pixels.height != snapshot_.height;
        rescaled = pixels.backing_scale != applied_host_.backing_scale;
        if ((resized || rescaled) && owns_layer_extent())
            update.extent = pixels;
        if (requested_vsync_ != ((snapshot_.flags & KHAOZ_GPU_PRESENTATION_VSYNC) != 0))
            update.vsync = requested_vsync_;
        const bool requested = (snapshot_.flags & KHAOZ_GPU_PRESENTATION_CAPTURE_REQUESTED) != 0;
        if (framebuffer_only_ == requested)
            update.framebuffer_only = !requested;
        if (!resized && !update.vsync && !update.framebuffer_only && pixels.available == available_ &&
            host.sequence == applied_host_.sequence && !(settled && awaiting_host_))
            return;
    }

    auto metadata = resized ? frame_target(pixels, {}) : nullptr;
    if (update.extent || update.vsync || update.framebuffer_only)
        update_cocoa_drawable_layer(attachment_.layer(), update);

    withdrawn_frame withdrawn;
    std::shared_ptr<const framebuffer> orphan;
    const std::lock_guard lock(device.state());
    if (target_)
        withdrawn = withdraw();
    applied_host_ = host;
    available_ = pixels.available;
    if (settled)
        awaiting_host_ = false;
    if (metadata) {
        metadata_ = std::move(metadata);
        orphan = std::move(orphan_);
        snapshot_.width = pixels.width;
        snapshot_.height = pixels.height;
    }
    if (resized || update.framebuffer_only)
        ++snapshot_.generation;
    if (update.framebuffer_only)
        framebuffer_only_ = *update.framebuffer_only;
    if (update.vsync) {
        snapshot_.flags &= ~gpu::abi_u32(KHAOZ_GPU_PRESENTATION_VSYNC);
        if (*update.vsync)
            snapshot_.flags |= KHAOZ_GPU_PRESENTATION_VSYNC;
    }
}

std::shared_ptr<const framebuffer> window_frames::bind_target(const recording& work) const noexcept {
    return work.window_target ? work.window_target : metadata_;
}

captured_frame window_frames::require_copyable() const {
    if ((snapshot_.flags & KHAOZ_GPU_PRESENTATION_CAPTURE_ENABLED) == 0)
        gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_SWAPCHAIN_NOT_COPYABLE,
                    "There is no copyable Metal drawable");
    return {target_, sequence(), drawable_id_};
}

void captured_frame::require_binding(const recording& work) const {
    const bool bound = work.frame_sequence == 0 ? work.swapchain_binding_sequence == sequence
                                                : work.frame_sequence == sequence && work.window_target == target;
    if (!bound)
        gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_SWAPCHAIN_NOT_BOUND,
                    "The recording must bind the current Metal drawable", work.command_id);
}

void captured_frame::retain_for_submit(recording& work) const noexcept {
    work.frame_sequence = sequence;
    work.frame_drawable_id = drawable_id;
    work.window_target = target;
    if (work.render.pass.needs_drawable())
        work.render.pass.attach_drawable(target);
}

void window_frames::require_current(const recording& work) const {
    if (work.frame_sequence == 0 || work.frame_sequence == sequence())
        return;
    khaoz_gpu_refusal details{};
    details.reason = KHAOZ_GPU_REASON_WINDOW_FRAME_STALE;
    details.subject = work.command_id;
    details.dynamic_offset.ring_base = work.frame_sequence;
    details.limit = sequence();
    throw gpu::refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The Metal recording refers to an earlier frame"};
}

void window_frames::bind_current(recording& work) const noexcept {
    work.frame_sequence = sequence();
    work.window_target = target_;
    work.frame_drawable_id = drawable_id_;
}

void window_frames::acquire(device& device, recording& work, khaoz_gpu_handle owner) {
    std::optional<cocoa_host_call> host;
    std::shared_ptr<const framebuffer> fallback;
    gpu::drawable_pixels pixels{};
    uint64_t acquire_epoch{};
    {
        const std::lock_guard lock(device.state());
        require_current(work);
        if (work.frame_sequence != 0)
            return;
        if (target_) {
            bind_current(work);
            return;
        }
        device.test_checkpoints().before_drawable_host.pause();
        host.emplace(device.activity(), cocoa_host_operation::acquire_drawable);
        if (!*host) {
            if (device.activity().closing())
                gpu::refuse(KHAOZ_ERROR_STALE_HANDLE, KHAOZ_GPU_REASON_STALE, "The Metal device is closing", owner);
            unavailable(framebuffer_token());
        }
        const auto published = metrics_.snapshot();
        if (device.activity().hosting(cocoa_host_operation::present) && configuration_pending(published))
            unavailable(framebuffer_token());
        acquire_epoch = published.epoch;
        const auto& host_pixels = published.pixels;
        pixels = {snapshot_.width, snapshot_.height,
                  !published.dirty && !awaiting_host_ && available_ && host_pixels.available &&
                      host_pixels.sequence == applied_host_.sequence,
                  host_pixels.sequence, host_pixels.backing_scale};
        fallback = orphan_;
    }

    drawable_image acquired;
    if (pixels.available) {
        const gpu::measured_wait call{device.counters() != nullptr ? &device.counters()->acquires : nullptr};
        acquired = next_cocoa_drawable(attachment_.layer());
    }
    device.route().require_live();

    if (acquired.texture && acquired.texture->width() == pixels.width && acquired.texture->height() == pixels.height &&
        acquired.texture->pixelFormat() == MTL::PixelFormatBGRA8Unorm) {
        const bool copyable = !acquired.texture->isFramebufferOnly();
        const auto id = acquired.drawable->drawableID();
        auto target = frame_target(pixels, std::make_shared<texture>(target_desc(pixels), std::move(acquired.texture)));
        const std::lock_guard lock(device.state());
        if (metrics_.snapshot().epoch == acquire_epoch) {
            drawable_ = std::move(acquired.drawable);
            drawable_id_ = id;
            target_ = std::move(target);
            fallback = std::move(orphan_);
            ++snapshot_.acquisitions;
            snapshot_.flags |= KHAOZ_GPU_PRESENTATION_DRAWABLE;
            if (copyable)
                snapshot_.flags |= KHAOZ_GPU_PRESENTATION_CAPTURE_ENABLED;
            bind_current(work);
            return;
        }
    }

    if (!fallback)
        fallback = frame_target(pixels, device.allocate_texture(target_desc(pixels)));
    const std::lock_guard lock(device.state());
    orphan_ = std::move(fallback);
    target_ = orphan_;
    bind_current(work);
}

void window_frames::accept_writer(render_receipt writer) noexcept {
    if (drawable_) {
        writer_ = std::move(writer);
        ++snapshot_.image_submissions;
    }
}

void window_frames::decorate_present_buffer(NS::SharedPtr<MTL::CommandBuffer>& commands) const {
    if (policy_.decorate_present_buffer != nullptr)
        commands = policy_.decorate_present_buffer(attachment_.layer(), *commands.get());
}

withdrawn_frame window_frames::withdraw() {
    ++snapshot_.sequence;
    snapshot_.flags &=
        ~(gpu::abi_u32(KHAOZ_GPU_PRESENTATION_DRAWABLE) | gpu::abi_u32(KHAOZ_GPU_PRESENTATION_CAPTURE_ENABLED));
    writer_ = {};
    drawable_id_ = 0;
    return {std::move(drawable_), std::move(target_)};
}

void window_frames::prepare_present(khaoz_gpu_handle owner, present_receipt& receipt) {
    retirement_.prepare(owner);
    receipt.sequence = sequence();
    receipt.writer = writer_;
}

void window_frames::publish_present(std::shared_ptr<present_receipt> receipt) {
    retirement_.publish(receipt);
    latest_present_ = std::move(receipt);
    ++snapshot_.presents;
}

} // namespace khaoz::metal
