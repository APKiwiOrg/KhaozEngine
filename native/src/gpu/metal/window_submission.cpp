#include "device.hpp"

namespace khaoz::metal {

void device::prepare_window(std::unique_ptr<gpu::window_lease> lease, gpu::device_open_options options,
                            cocoa_frame_policy policy) {
    window_ = std::make_unique<window_frames>(std::move(lease), adapter(), options, policy, activity_);
    cocoa_owner_ = true;
}

khaoz_gpu_handle device::publish_window(const khaoz_gpu_device_desc& request) {
    try {
        owner_ = gpu::registry().add_device(shared_from_this());
        route().bind(owner_);
        window_->publish(owner_);
        report_identity(owner_, request);
    } catch (...) {
        route().bind(0);
        if (owner_ != 0)
            gpu::registry().rollback_presentation({owner_, window_->framebuffer_token()});
        window_->restore_host();
        throw;
    }
    return owner_;
}

khaoz_gpu_handle open_cocoa_frame_device(const khaoz_gpu_device_desc& request, gpu::device_open_options options,
                                         std::unique_ptr<gpu::window_lease> lease, cocoa_frame_policy policy) {
    require_cocoa_main_thread();
    require_cocoa_frame_count(options.frames_in_flight);
    const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
    auto candidate = std::make_shared<device>(options.frames_in_flight);
    candidate->freeze_pipeline_diagnostics(options.diagnostic_features);
    candidate->open(request);
    candidate->prepare_window(std::move(lease), options, policy);
    return candidate->publish_window(request);
}

khaoz_gpu_presentation_snapshot device::read_presentation(khaoz_gpu_handle owner) {
    if (!cocoa_owner_)
        return backend_device::read_presentation(owner);
    const device_activity::lease active(activity_);
    require_call(owner);
    if (!active)
        gpu::refuse(KHAOZ_ERROR_STALE_HANDLE, KHAOZ_GPU_REASON_STALE, "The Metal device is closing", owner);
    const std::lock_guard lock(state_);
    return window_->snapshot();
}

void device::configure_presentation(khaoz_gpu_handle owner, const khaoz_gpu_presentation_config& config) {
    if (!cocoa_owner_) {
        backend_device::configure_presentation(owner, config);
        return;
    }
    const device_activity::lease active(activity_);
    require_call(owner);
    if (!active)
        gpu::refuse(KHAOZ_ERROR_STALE_HANDLE, KHAOZ_GPU_REASON_STALE, "The Metal device is closing", owner);
    const std::lock_guard lock(state_);
    window_->configure(config);
}

void device::bind_framebuffer(recording& work, khaoz_gpu_handle token, std::shared_ptr<const framebuffer> requested,
                              const khaoz_gpu_attachment_store_desc& stores) {
    uint64_t binding_sequence{};
    if (window_ && window_->is_framebuffer(token)) {
        const std::lock_guard lock(state_);
        requested = window_->bind_target(work);
        binding_sequence = window_->sequence();
    }
    work.render.pass.bind(work, std::move(requested), stores);
    if (binding_sequence != 0)
        work.swapchain_binding_sequence = binding_sequence;
}

captured_frame device::copyable_frame(khaoz_gpu_handle owner) {
    if (!cocoa_owner_)
        gpu::refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED,
                    "Metal swapchain capture requires a Cocoa window", owner);
    const std::lock_guard lock(state_);
    return window_->require_copyable();
}

void device::prepare_drawable_write(recording& work) {
    if (!work.render.pass.needs_drawable())
        return;
    if (window_->split_enabled() && work.encoded && !work.timestamps)
        submit_prefix(work);
    window_->acquire(*this, work, owner_);
    work.render.pass.attach_drawable(work.window_target);
}

void device::submit_prefix(recording& work) {
    auto prefix_work = open_recording(work.command_id);
    const submission_turn turn(*this);
    flush_setup_under_turn();
    work.finish();
    std::swap(work.commands, prefix_work->commands);
    std::swap(work.slot, prefix_work->slot);
    prefix_work->uses = std::move(work.uses);
    prefix_work->segment = work.segment;
    prefix_work->reservation = work.reservation;
    prefix_work->split_prefix = true;
    command_list prefix{.work = std::move(prefix_work)};
    try {
        commit(prefix, {}, {});
    } catch (...) {
        if (prefix.work) {
            std::swap(work.commands, prefix.work->commands);
            std::swap(work.slot, prefix.work->slot);
            work.uses = std::move(prefix.work->uses);
        }
        throw;
    }
    work.encoded = false;
    route().require_live();
}

std::shared_ptr<const present_receipt> device::latest_present() {
    const std::lock_guard lock(state_);
    return window_ ? window_->latest_present() : nullptr;
}

void device::frame_boundary(khaoz_gpu_handle owner) {
    if (!cocoa_owner_) {
        backend_device::frame_boundary(owner);
        return;
    }
    static_cast<void>(frame_boundary_trace(owner, nullptr));
}

bool device::frame_boundary_trace(khaoz_gpu_handle owner, const char* path) {
    const device_activity::lease active(activity_);
    require_call(owner);
    if (!active)
        gpu::refuse(KHAOZ_ERROR_STALE_HANDLE, KHAOZ_GPU_REASON_STALE, "The Metal device is closing", owner);
    if (!cocoa_owner_)
        gpu::refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED, "Only Cocoa Metal can trace a frame", owner);

    std::optional<cocoa_host_call> host;
    const auto refuse_busy = [owner] {
        gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_WINDOW_QUEUE_BUSY,
                    "The Metal device is in a Cocoa host call", owner);
    };
    const auto enter_host = [&] {
        host.emplace(activity_, cocoa_host_operation::present);
        if (*host)
            return;
        if (activity_.closing())
            gpu::refuse(KHAOZ_ERROR_STALE_HANDLE, KHAOZ_GPU_REASON_STALE, "The Metal device is closing", owner);
        refuse_busy();
    };
    if (activity_.hosting())
        refuse_busy();

    const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
    const bool owner_thread = on_cocoa_main_thread();
    std::optional<cocoa_host_call> update;
    bool schedule{};
    {
        withdrawn_frame unused;
        const submission_turn turn(*this);
        const std::lock_guard lock(state_);
        if (activity_.hosting())
            refuse_busy();
        // Present admission reserves the queue through commit without holding the submission gate.
        enter_host();
        if (owner_thread && window_->configuration_pending())
            update.emplace(activity_, cocoa_host_operation::update_layer);
        schedule = window_->has_writer();
        if (!schedule)
            unused = window_->withdraw();
    }

    if (schedule)
        schedule_window_present(owner);

    if (owner_thread && !update) {
        const std::lock_guard lock(state_);
        if (!window_->has_target())
            update.emplace(activity_, cocoa_host_operation::update_layer);
    }
    if (update && *update)
        window_->apply_configuration(*this);
    return service_frame_trace(path);
}

bool device::service_frame_trace(const char* path) {
    if (!trace_.active()) {
        if (path != nullptr)
            trace_.start(*queue_.get(), path);
        return path != nullptr;
    }
    std::shared_ptr<const present_receipt> present;
    std::shared_ptr<completion_signal> writer;
    {
        const std::lock_guard lock(state_);
        present = window_->latest_present();
        if (!pending_.empty())
            writer = pending_.back()->completion;
    }
    if (writer)
        static_cast<void>(writer->wait(DISPATCH_TIME_FOREVER));
    if (present)
        static_cast<void>(present->buffer_completed.wait(DISPATCH_TIME_FOREVER));
    trace_.stop();
    return false;
}

void window_frames::observe_retirement(MTL::Drawable& drawable, MTL::CommandBuffer& buffer,
                                       std::shared_ptr<present_receipt> receipt) {
    receipt->drawable_id = drawable.drawableID();
    const auto observer = policy_.observe_retirement;
    const auto retired = std::shared_ptr<std::atomic_bool>(receipt, &receipt->drawable_retired);
    if (observer != nullptr)
        observer(attachment_.layer(), buffer, retired);
    else
        observe_cocoa_drawable_release(drawable, retired);
    // Metal copies a block's C++ captures, while a reference parameter would outlive its referent.
    const auto report_presentation = [receipt = std::move(receipt),
                                      observe_terminal = observer == nullptr](MTL::Drawable* reported) {
        const auto callback_pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
        const auto id = reported->drawableID();
        receipt->reported_drawable_id.store(id, std::memory_order_relaxed);
        receipt->presented_time.store(reported->presentedTime(), std::memory_order_relaxed);
        receipt->presented_callback.store(true, std::memory_order_release);
        if (observe_terminal && id == receipt->drawable_id)
            receipt->drawable_retired.store(true);
    };
    drawable.addPresentedHandler(^(MTL::Drawable* reported) {
      report_presentation(reported);
    });
}

void device::schedule_window_present(khaoz_gpu_handle owner) {
    withdrawn_frame frame;
    auto present = open_recording(owner);
    window_->decorate_present_buffer(present->commands);
    const auto receipt = std::make_shared<present_receipt>();
    const auto route = completion_;
    const auto slot = present->slot;
    route->require_live();
    {
        const std::lock_guard lock(state_);
        window_->prepare_present(owner, *receipt);
        frame = window_->withdraw();
    }
    window_->observe_retirement(*frame.drawable.get(), *present->commands.get(), receipt);
    present->commands->presentDrawable(frame.drawable.get());
    present->commands->addCompletedHandler(^(MTL::CommandBuffer* finished) {
      if (route->enabled() && finished->status() == MTL::CommandBufferStatusError) {
          const auto callback_pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
          const auto* error = finished->error();
          route->publish(error == nullptr ? -1 : static_cast<int32_t>(error->code()));
      }
      slot->release();
      receipt->buffer_completed.signal();
    });
    present->commands->commit();
    const std::lock_guard lock(state_);
    window_->publish_present(receipt);
}

} // namespace khaoz::metal
