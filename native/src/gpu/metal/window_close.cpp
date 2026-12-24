#include "device.hpp"

#include <algorithm>

namespace khaoz::metal {
namespace {

constexpr uint64_t close_budget_ns = NSEC_PER_SEC;

class close_attempt {
  public:
    close_attempt(bool& active, khaoz_gpu_handle owner) : active_(active) {
        if (active_)
            refuse_busy(owner);
        active_ = true;
    }

    ~close_attempt() { active_ = false; }
    close_attempt(const close_attempt&) = delete;
    close_attempt& operator=(const close_attempt&) = delete;

    [[noreturn]] static void refuse_busy(khaoz_gpu_handle owner) {
        khaoz_gpu_refusal refusal{};
        refusal.reason = KHAOZ_GPU_REASON_WINDOW_QUEUE_BUSY;
        refusal.subject = owner;
        refusal.actual_kind = KHAOZ_GPU_WINDOW_COCOA;
        throw gpu::refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, refusal, "The Metal device is in a Cocoa host call"};
    }

  private:
    bool& active_;
};

[[noreturn]] void refuse_close(khaoz_gpu_handle owner, const char* operation, int32_t fault, bool cocoa_window = true) {
    khaoz_gpu_refusal refusal{};
    refusal.reason = KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE;
    refusal.subject = owner;
    refusal.actual_kind = cocoa_window ? gpu::abi_u32(KHAOZ_GPU_WINDOW_COCOA) : 0;
    refusal.driver_call = operation;
    refusal.driver_result = fault;
    throw gpu::refusal_error{KHAOZ_ERROR_FAULTED, refusal, "The Metal device could not finish the close operation"};
}

} // namespace

void device::drain_for_close(close_drain_request request) {
    const auto [owner, timeout_ns] = request;
    if (cocoa_owner_)
        require_cocoa_main_thread();
    const wait_budget budget(std::min(timeout_ns, close_budget_ns));
    const auto refuse_pending = [&](const char* operation) {
        route().require_live();
        if (activity_.hosting())
            close_attempt::refuse_busy(owner);
        refuse_close(owner, operation, 0, cocoa_owner_);
    };
    std::vector<std::shared_ptr<completion_signal>> accepted;
    {
        if (activity_.hosting())
            refuse_pending("submission_admission");
        const submission_turn turn(*this, true);
        if (!turn)
            refuse_pending("submission_admission");
        const std::unique_lock lock(state_, std::try_to_lock);
        if (!lock || activity_.hosting())
            refuse_pending("submission_admission");
        for (const auto& item : pending_)
            if (!item->completion->ready())
                accepted.push_back(item->completion);
    }
    for (const auto& completion : accepted)
        if (!budget.wait(*completion, route()))
            refuse_pending("MTLCommandBuffer.renderCompletion");
    route().require_live();
}

void device::close_cocoa(khaoz_gpu_handle owner) {
    require_cocoa_main_thread();
    const close_attempt attempt(cocoa_closing_, owner);
    if (activity_.admit_close() == device_activity::close_result::host_busy)
        close_attempt::refuse_busy(owner);

    const auto deadline = dispatch_time(DISPATCH_TIME_NOW, static_cast<int64_t>(close_budget_ns));
    if (!activity_.wait_for_idle(deadline))
        refuse_close(owner, "device_activity", route().fault());

    // A lost device may never finish this work, so its close waits out the budget once and goes on.
    const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
    for (const auto& item : pending_)
        if (!item->completion->wait(deadline) && !route().lost())
            refuse_close(owner, "MTLCommandBuffer.renderCompletion", 0);
    if (const auto* operation = window_->finish_retirement(deadline); operation != nullptr && !route().lost())
        refuse_close(owner, operation, 0);
    trace_.stop();

    if (window_->has_target())
        static_cast<void>(window_->withdraw());
    if (const auto* operation = window_->detach_for_close())
        refuse_close(owner, operation, route().fault());
    try {
        destroy_after_drain(owner);
    } catch (const std::bad_alloc&) {
        refuse_close(owner, "detach_device", route().fault());
    }
}

} // namespace khaoz::metal
