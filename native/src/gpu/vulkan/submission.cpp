#include "dispatch.hpp"

#include <algorithm>
#include <bit>
#include <limits>

namespace khaoz::vulkan {
namespace {

class buffer_submission {
  public:
    explicit buffer_submission(const recording& work) : work_(work) {
        for (const auto& resource : work_.buffers)
            resource->submission_pending = true;
    }
    ~buffer_submission() {
        for (const auto& resource : work_.buffers)
            resource->submission_pending = false;
    }
    buffer_submission(const buffer_submission&) = delete;
    buffer_submission& operator=(const buffer_submission&) = delete;

  private:
    const recording& work_;
};

} // namespace

void device::require_open() const {
    if (is_closing())
        gpu::refuse(KHAOZ_ERROR_FAULTED, KHAOZ_GPU_REASON_DEVICE_STATE, "The GPU device is closing");
}

void device::require_operational() const {
    require_open();
    if (window_frames_.close_pending)
        gpu::refuse(KHAOZ_ERROR_FAULTED, KHAOZ_GPU_REASON_DEVICE_STATE, "The window is awaiting close", token_);
    if (token_ != 0)
        gpu::require_known_outcome(gpu::registry().inspect(0, token_, KHAOZ_GPU_KIND_DEVICE), token_);
}

void device::require_live() const {
    require_operational();
    gpu::require_not_lost(token_);
}

VkResult device::fault() const {
    if (token_ == 0)
        return VK_SUCCESS;
    const auto state = gpu::registry().inspect(0, token_, KHAOZ_GPU_KIND_DEVICE);
    return static_cast<VkResult>(std::bit_cast<int32_t>(state.payload()));
}

void device::publish_fault(VkResult result, const char* call) {
    if (token_ != 0)
        gpu::registry().set_device_fault(
            token_, {std::bit_cast<uint32_t>(static_cast<int32_t>(result)), result == VK_ERROR_DEVICE_LOST, call});
}

void device::queue_check(VkResult result, driver_call call) {
    if (result == VK_ERROR_DEVICE_LOST) {
        publish_fault(result, call.name);
        gpu::require_not_lost(token_);
        gpu::refuse_driver(KHAOZ_ERROR_FAULTED, KHAOZ_GPU_REASON_DEVICE_LOST, call.diagnostic, result, call.name);
    }
    check(result, call);
}

void device::flush_texture_setup(device_state_lock& lock) {
    detach_texture_setup();
    if (!detached_texture_setup_.empty()) {
        while_unlocked(lock, [&] { flush_detached_texture_setup(gate_access::blocking); });
        require_live();
    }
}

void device::detach_texture_setup() {
    if (texture_setup_ != nullptr)
        detached_texture_setup_.emplace_back().work = std::move(texture_setup_);
}

bool device::flush_detached_texture_setup(gate_access access) {
    while (!detached_texture_setup_.empty()) {
        auto& setup = detached_texture_setup_.front();
        if (!setup.sealed) {
            try {
                setup.work->end();
            } catch (const gpu::refusal_error& error) {
                publish_fault(static_cast<VkResult>(error.details.driver_result), error.details.driver_call);
                throw;
            }
            setup.sealed = true;
        }
        const auto sequence = submit_to_queue(setup.work, access);
        if (sequence == 0)
            return false;
        // Setup records device images with private upload buffers.
        submitted_.store(sequence);
        detached_texture_setup_.pop_front();
    }
    return true;
}

uint64_t device::submit(submission_admission admission, const std::shared_ptr<recording>& work) {
    const buffer_submission reservations{*work};
    return submit_recording(admission.state, work);
}

uint64_t device::submit_recording(device_state_lock& lock, const std::shared_ptr<recording>& work) {
    const auto sync = window_submit_sync(*work);
    const auto index = while_unlocked(lock, [&] { return submit_to_queue(work, gate_access::blocking, sync); });
    publish_image_writer(*work, index);
    for (const auto& resource : work->buffers)
        resource->last_use = index;
    uniforms.note_submission(work->uniform_segments(), index);
    timestamp_host_work_ |= work->has_timestamps();
    submitted_.store(index);
    return index;
}

device::retirement_slot* device::reserve_retirement(uint64_t sequence, gate_access access) {
    std::unique_lock retirement(retirement_mutex_, std::defer_lock);
    if (access == gate_access::bounded) {
        if (!retirement.try_lock())
            return nullptr;
    } else {
        retirement.lock();
    }

    // A rejected attempt leaves its unpublished slot empty for the next attempt at this value.
    if (pending_.empty() || pending_.back().sequence != sequence)
        pending_.emplace_back(sequence);
    return &pending_.back();
}

uint64_t device::submit_to_queue(const std::shared_ptr<recording>& work, gate_access access, frame_submit_sync sync) {
    const auto submitted = submitted_.load();
    if (submitted == std::numeric_limits<uint64_t>::max()) {
        gpu::refuse(KHAOZ_ERROR_FAULTED, KHAOZ_GPU_REASON_DEVICE_STATE, "The GPU completion timeline is exhausted");
    }
    const uint64_t index = submitted + 1;
    auto signal = info<VkSemaphoreSubmitInfo>(VK_STRUCTURE_TYPE_SEMAPHORE_SUBMIT_INFO);
    signal.semaphore = timeline_;
    signal.value = index;
    signal.stageMask = VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT;
    std::array<VkCommandBufferSubmitInfo, 3> commands{};
    auto submission = info<VkSubmitInfo2>(VK_STRUCTURE_TYPE_SUBMIT_INFO_2);
    for (const auto part : {sync.first_layout, work->front_commands(), work->commands}) {
        if (part != VK_NULL_HANDLE)
            commands.at(submission.commandBufferInfoCount++) = {VK_STRUCTURE_TYPE_COMMAND_BUFFER_SUBMIT_INFO, nullptr,
                                                                part, 0};
    }
    submission.pCommandBufferInfos = commands.data();
    auto acquire = info<VkSemaphoreSubmitInfo>(VK_STRUCTURE_TYPE_SEMAPHORE_SUBMIT_INFO);
    if (sync.acquire != VK_NULL_HANDLE) {
        acquire.semaphore = sync.acquire;
        acquire.stageMask = VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT;
        submission.waitSemaphoreInfoCount = 1;
        submission.pWaitSemaphoreInfos = &acquire;
    }
    submission.signalSemaphoreInfoCount = 1;
    submission.pSignalSemaphoreInfos = &signal;

    poll();
    if (token_ != 0)
        gpu::require_unfaulted(token_);
    // MoltenVK signals the submit fence after its Metal timestamp completion handlers.
    const VkFence done = physical.moltenvk && window_frames_.framebuffer_token != 0 && work->has_timestamps()
                             ? work->prepare_host_completion()
                             : VK_NULL_HANDLE;
    auto* slot = reserve_retirement(index, access);
    if (slot == nullptr)
        return 0;
    const uint32_t deferred =
        work->updates_all_uniform_frames() && counters_ != nullptr ? uniforms.busy_segments(completed()) : 0;
    const VkResult result = api.vkQueueSubmit2(queue_, 1, &submission, done);
    if (result == VK_SUCCESS && deferred != 0) {
        slot->deferred_patches = deferred;
        counters_->defer(deferred);
    }
    if (result != VK_ERROR_OUT_OF_HOST_MEMORY && result != VK_ERROR_OUT_OF_DEVICE_MEMORY) {
        // Retirement cannot reach this slot until the submitter publishes its timeline value.
        slot->work = work;
        if (result != VK_SUCCESS)
            publish_fault(result, "vkQueueSubmit2");
    }
    queue_check(result, {"vkQueueSubmit2", "Could not submit GPU work"});
    return index;
}

uint64_t device::poll() {
    const auto cutoff = submitted_.load();
    if (!is_closing() && fault() == VK_SUCCESS && completed() < cutoff)
        query_completion(cutoff);
    return completed();
}

void device::query_completion(uint64_t cutoff) {
    uint64_t through{};
    queue_check(api.vkGetSemaphoreCounterValue(handle, timeline_, &through),
                {"vkGetSemaphoreCounterValue", "Could not poll GPU completion"});
    // The driver can signal a submission before the submitter publishes its timeline value.
    observe_completion(std::min(through, cutoff));
}

bool device::drain(submission_admission admission, uint64_t timeout_ns) {
    require_open();
    gpu::require_not_lost(token_);
    require_live();

    const bool unbounded = timeout_ns == std::numeric_limits<uint64_t>::max();
    const active_operation lifetime{*this, admission.state};
    detach_texture_setup();
    admission.state.unlock();
    if (!flush_detached_texture_setup(unbounded ? gate_access::blocking : gate_access::bounded))
        return false;
    const timeline_wait request{submitted_.load(), timeout_ns};
    auto* counter = counters_ != nullptr ? &counters_->drains : nullptr;
    if (physical.moltenvk && window_frames_.framebuffer_token == 0 && timestamp_host_work_ && unbounded) {
        // Host query publication requires device idle under the same queue admission as the cutoff.
        if (request.cutoff > completed())
            query_completion(request.cutoff);
        const bool measure = counter != nullptr && request.cutoff > completed();
        const auto start = measure ? gpu::wait_counter::clock::now() : gpu::wait_counter::clock::time_point{};
        const auto result = api.vkDeviceWaitIdle(handle);
        if (measure)
            counter->record(start);
        queue_check(result, {"vkDeviceWaitIdle", "Could not complete host timestamp queries"});
        timestamp_host_work_ = false;
        observe_completion(request.cutoff);
    }
    admission.queue.unlock();
    return wait_and_release(request, counter);
}

void* device::map_staging(submission_admission admission, std::shared_ptr<buffer> target, staging_map_request request) {
    constexpr auto forever = std::numeric_limits<uint64_t>::max();
    const active_operation active{*this, admission.state};
    auto lease = std::move(target);
    try {
        require_map_closed(lease->mapping_mode(), {request.id, request.mode});
        flush_texture_setup(admission.state);
        gpu::registry().inspect(token_, request.id, request.kind);
        require_live();
        require_map_closed(lease->mapping_mode(), {request.id, request.mode});
    } catch (...) {
        admission.state.unlock();
        admission.queue.unlock();
        lease.reset();
        throw;
    }
    const bool reads = request.mode != gpu::abi_u32(KHAOZ_GPU_MAP_WRITE);
    const auto cutoff = reads ? submitted_.load() : lease->last_use;
    auto* counter = reads && counters_ != nullptr ? &counters_->drains : nullptr;
    lease->reserve_map(request.mode);
    gpu::registry().set_map(request.id, request.mode);
    admission.state.unlock();
    admission.queue.unlock();

    void* data{};
    try {
        if (!wait_and_release({cutoff, forever}, counter))
            gpu::refuse(KHAOZ_ERROR_FAULTED, KHAOZ_GPU_REASON_DEVICE_STATE, "Could not drain GPU work before mapping",
                        request.id);
        require_live();
        gpu::registry().inspect(token_, request.id, request.kind);
        translate_device_loss(*this, [&] { data = lease->map(request.mode); });
    } catch (...) {
        gpu::registry().clear_map_if_live(request.id);
        lease->cancel_map();
        throw;
    }
    gpu::registry().inspect(token_, request.id, request.kind);
    return data;
}

bool device::wait_for_timeline(timeline_wait request, gpu::wait_counter* counter) {
    if (request.cutoff > completed()) {
        auto wait_info = info<VkSemaphoreWaitInfo>(VK_STRUCTURE_TYPE_SEMAPHORE_WAIT_INFO);
        wait_info.semaphoreCount = 1;
        wait_info.pSemaphores = &timeline_;
        wait_info.pValues = &request.cutoff;
        const auto start =
            counter != nullptr ? gpu::wait_counter::clock::now() : gpu::wait_counter::clock::time_point{};
        const auto result = api.vkWaitSemaphores(handle, &wait_info, request.timeout_ns);
        if (counter != nullptr)
            counter->record(start);
        if (result == VK_TIMEOUT)
            return false;
        queue_check(result, {"vkWaitSemaphores", "Could not wait for GPU completion"});
        observe_completion(request.cutoff);
    }
    return true;
}

uint64_t device::host_completion_budget::remaining() const noexcept {
    if (timeout_ns == 0 || timeout_ns == std::numeric_limits<uint64_t>::max())
        return timeout_ns;
    const auto elapsed = std::chrono::duration_cast<std::chrono::nanoseconds>(gpu::wait_counter::clock::now() - start);
    return timeout_ns - std::min(timeout_ns, static_cast<uint64_t>(elapsed.count()));
}

const char* device::wait_for_submitted(timeline_wait request, gpu::wait_counter* counter) {
    if (!physical.moltenvk || window_frames_.framebuffer_token == 0)
        return wait_for_timeline(request, counter) ? nullptr : "vkWaitSemaphores";

    const host_completion_budget budget{request.timeout_ns, gpu::wait_counter::clock::now()};
    if (!wait_for_timeline(request, counter))
        return "vkWaitSemaphores";

    constexpr auto forever = std::numeric_limits<uint64_t>::max();
    std::vector<std::shared_ptr<recording>> host_pending;
    {
        std::unique_lock retirement(retirement_mutex_, std::defer_lock);
        if (request.timeout_ns == forever)
            retirement.lock();
        else if (!retirement.try_lock())
            return "submission_retirement";
        for (const auto& item : pending_) {
            if (item.sequence > request.cutoff)
                break;
            if (item.work && item.work->has_host_completion())
                host_pending.push_back(item.work);
        }
    }
    for (const auto& work : host_pending) {
        const auto result = work->wait_host_completion(budget.remaining());
        if (result == VK_TIMEOUT)
            return "vkWaitForFences";
        queue_check(result, {"vkWaitForFences", "Could not wait for host timestamp publication"});
    }
    return nullptr;
}

const char* device::wait_for_closing_submissions(timeline_wait request) {
    const host_completion_budget budget{request.timeout_ns, gpu::wait_counter::clock::now()};
    if (!wait_for_timeline(request))
        return "vkWaitSemaphores";
    if (!physical.moltenvk)
        return nullptr;

    const auto result = retire_recordings(request.cutoff, gate_access::bounded, budget);
    if (!result)
        return "submission_retirement";
    if (*result == VK_TIMEOUT)
        return "vkWaitForFences";
    queue_check(*result, {"vkWaitForFences", "Could not wait for host timestamp publication"});
    return nullptr;
}

bool device::wait_and_release(timeline_wait request, gpu::wait_counter* counter) {
    if (counter != nullptr && request.cutoff > completed())
        query_completion(request.cutoff);
    if (wait_for_submitted(request, request.timeout_ns == 0 ? nullptr : counter) != nullptr)
        return false;
    const auto access =
        request.timeout_ns == std::numeric_limits<uint64_t>::max() ? gate_access::blocking : gate_access::bounded;
    if (!retire_recordings(request.cutoff, access))
        return false;
    descriptors.retry_pending();
    return true;
}

void device::observe_completion(uint64_t through) noexcept {
    auto observed = completed();
    while (observed < through && !completed_.compare_exchange_weak(observed, through)) {
    }
}

void device::release_completed(device_state_lock& lock, uint64_t cutoff, std::optional<khaoz_gpu_handle> disposed,
                               std::shared_ptr<const void> accepted) {
    const active_operation active{*this, lock};
    auto child = disposed ? gpu::registry().remove(token_, *disposed) : std::shared_ptr<void>{};
    lock.unlock();
    retire_recordings(cutoff);
    accepted.reset();
    child.reset();
    descriptors.retry_pending();
}

bool device::retire_recordings(uint64_t cutoff, gate_access access) noexcept {
    const auto result = retire_recordings(cutoff, access, {});
    if (result == VK_ERROR_DEVICE_LOST)
        publish_fault(*result, "vkWaitForFences");
    return result.has_value();
}

std::optional<VkResult> device::retire_recordings(uint64_t cutoff, gate_access access,
                                                  host_completion_budget budget) noexcept {
    std::unique_lock retirement(retirement_mutex_, std::defer_lock);
    const auto admit = [&] {
        if (access == gate_access::bounded)
            return retirement.try_lock();
        retirement.lock();
        return true;
    };
    if (!admit())
        return std::nullopt;
    while (!pending_.empty() && pending_.front().sequence <= cutoff) {
        if (pending_.front().work && pending_.front().work->has_host_completion()) {
            auto head = pending_.front().work;
            retirement.unlock();
            const auto result = head->wait_host_completion(budget.remaining());
            if (result != VK_SUCCESS)
                return result;
            if (!admit())
                return std::nullopt;
            if (pending_.empty() || pending_.front().work != head) {
                retirement.unlock();
                head.reset();
                if (!admit())
                    return std::nullopt;
                continue;
            }
        }
        const auto sequence = pending_.front().sequence;
        const bool last = sequence == cutoff;
        auto work = std::move(pending_.front().work);
        const auto deferred = pending_.front().deferred_patches;
        if (deferred != 0)
            counters_->retire(deferred);
        pending_.pop_front();
        retirement.unlock();
        uploads_.advance(sequence);
        // A present sync can publish the timeline value of a rejected recording's empty slot.
        if (work)
            work->recycle_uploads();
        work.reset();
        if (last)
            return VK_SUCCESS;
        if (!admit())
            return std::nullopt;
    }
    return VK_SUCCESS;
}

} // namespace khaoz::vulkan
