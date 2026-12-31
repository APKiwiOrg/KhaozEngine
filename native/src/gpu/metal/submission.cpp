#include "device.hpp"

#include <algorithm>

namespace khaoz::metal {

device::submission_turn::submission_turn(device& owner, bool bounded) : owner_(owner) {
    const auto presenting = [&owner] {
        return owner.cocoa_owner_ && owner.activity_.hosting(cocoa_host_operation::present);
    };
    if (!presenting()) {
        entered_ =
            dispatch_semaphore_wait(owner.submit_gate_, bounded ? DISPATCH_TIME_NOW : DISPATCH_TIME_FOREVER) == 0;
        if (!entered_ || !presenting())
            return;
        dispatch_semaphore_signal(owner.submit_gate_);
        entered_ = false;
    }
    if (!bounded)
        gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_WINDOW_QUEUE_BUSY,
                    "The Metal queue is scheduling a Cocoa present", owner.owner_);
}

device::submission_turn::~submission_turn() {
    if (entered_)
        dispatch_semaphore_signal(owner_.submit_gate_);
}

std::shared_ptr<submission> device::next_submission() const {
    const auto value = submitted_.load();
    if (value == std::numeric_limits<uint64_t>::max())
        gpu::refuse(KHAOZ_ERROR_FAULTED, KHAOZ_GPU_REASON_DEVICE_STATE, "The Metal submission sequence is exhausted");
    return std::make_shared<submission>(value + 1);
}

uint64_t device::ready_value() const noexcept {
    // Pending queue mutations hold both device state and the readback gate.
    auto through = completed_.load(std::memory_order_acquire);
    for (const auto& item : pending_) {
        if (item->value <= through)
            continue;
        if (!item->published || !item->completion->ready())
            break;
        through = item->value;
    }
    return through;
}

uint64_t device::completed_value() noexcept {
    const auto through = ready_value();
    completed_.store(through, std::memory_order_release);
    return through;
}

bool device::fence_ready(const fence& completion) {
    const std::lock_guard lock(readback_gate_);
    const auto target = completion.target.load();
    return target != 0 && target <= ready_value();
}

std::unique_lock<gpu::observed_mutex> device::readback_admission(bool bounded) {
    if (bounded)
        return std::unique_lock(readback_gate_, std::try_to_lock);
    return std::unique_lock(readback_gate_);
}

void device::retire_completed(submissions& retired) noexcept {
    const auto through = completed_value();
    while (!pending_.empty() && pending_.front()->value <= through)
        retired.splice(retired.end(), pending_, pending_.begin());
}

void device::submit(command_list& list, khaoz_gpu_handle owner, std::span<const khaoz_gpu_handle> fence_ids) {
    std::vector<std::shared_ptr<fence>> fences;
    fences.reserve(fence_ids.size());
    for (auto id : fence_ids)
        fences.push_back(gpu::registry().get<fence>(owner, id, KHAOZ_GPU_KIND_FENCE));

    const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
    const submission_turn turn(*this);
    if (!route().lost()) {
        if (window_) {
            const std::lock_guard lock(state_);
            window_->require_current(*list.work);
        }
        flush_setup_under_turn();
        list.work->buffer();
    }
    commit(list, fence_ids, fences);
}

void device::commit(command_list& list, std::span<const khaoz_gpu_handle> fence_ids,
                    std::span<const std::shared_ptr<fence>> fences) {
    std::unique_ptr<recording> work;
    submissions retired;
    if (route().lost()) {
        work = std::move(list.work);
        return;
    }
    auto item = next_submission();
    submissions admitted{item};
    submissions prefix;
    if (list.work->split_prefix)
        prefix.push_back(item);
    list.work->reserve_uses(list.work->front.writes().size());
    {
        std::unique_lock lock(state_);
        await_uniform_segment(*list.work, lock);
        for (std::size_t i = 0; i < fences.size(); ++i) {
            if (fences[i]->target != 0)
                gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_FENCE_BUSY,
                            "The Metal completion fence must be reset before submission", fence_ids[i]);
            if (std::find(fence_ids.begin(), fence_ids.begin() + static_cast<std::ptrdiff_t>(i), fence_ids[i]) !=
                fence_ids.begin() + static_cast<std::ptrdiff_t>(i))
                gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_FENCE_BUSY,
                            "The Metal completion fence appears twice", fence_ids[i]);
        }
        {
            const std::lock_guard admission(readback_gate_);
            retire_completed(retired);
            for (const auto& use : list.work->uses)
                require_gpu_access(use);
            for (const auto& write : list.work->front.writes())
                require_gpu_access(write.target);
            work = std::move(list.work);
            work->claim.reset();
            item->uses = std::move(work->uses);
            work->front.land(item->uses);
            pending_.splice(pending_.end(), admitted);
        }
        if (work->reservation) {
            auto& prefixes = work->reservation->prefixes;
            if (work->split_prefix)
                prefixes.splice(prefixes.end(), prefix);
            else
                item->prefixes.splice(item->prefixes.end(), prefixes);
        }
        if (work->tracks_segment)
            segment_owner_[work->segment] = item->value;
    }

    item->timestamp_keepalive = work->timestamps;
    if (!schedule(*work, item)) {
        {
            const std::lock_guard lock(state_);
            {
                const std::lock_guard admission(readback_gate_);
                admitted.splice(admitted.end(), pending_, std::prev(pending_.end()));
            }
            if (work->split_prefix)
                work->reservation->prefixes.pop_back();
            if (work->tracks_segment)
                segment_owner_[work->segment] = 0;
        }
        publication_changed_.notify_all();
        return;
    }

    {
        std::lock_guard lock(state_);
        item->published = true;
        if (work->timestamps)
            work->timestamps->submission->store(item->value);
        submitted_ = item->value;
        if (work->frame_sequence != 0)
            window_->accept_writer({item->value, item->completion});
        if (!work->split_prefix)
            trace_.note_submission();
        for (const auto& completion : fences)
            completion->target = item->value;
    }
    publication_changed_.notify_all();
    test_checkpoints_.after_publication.pause();
}

bool device::schedule(recording& work, const std::shared_ptr<submission>& item) {
    if (route().lost())
        return false;
    const auto completion = completion_;
    const auto signal = item->completion;
    const auto setup_keepalive = item->uploads.empty() ? std::shared_ptr<submission>{} : item;
    const std::weak_ptr pool_ref = upload_pool_;
    item->buffer_uploads = std::move(work.buffer_uploads);
    const auto upload_keepalive = item->buffer_uploads.empty() ? std::shared_ptr<submission>{} : item;
    const auto sequence = item->value;
    __block auto slot = work.slot;
    __block auto lifetime = work.lifetime;
    const auto timestamp_keepalive = item->timestamp_keepalive ? item : std::shared_ptr<submission>{};
    work.commands->addCompletedHandler(^(MTL::CommandBuffer* finished) {
      completion->publish_failure(*finished);
      slot->release();
      // Whoever the signal wakes may ask at once whether this recording is over, and its slot is a part of that sign.
      slot.reset();
      lifetime.reset();
      // A lost device can drop pending receipts before an unretained setup buffer completes.
      static_cast<void>(setup_keepalive);
      if (timestamp_keepalive)
          timestamp_keepalive->timestamp_keepalive.reset();
      completion->before_signal_for_tests().pause();
      if (const auto pool = pool_ref.lock()) {
          pool->advance(sequence);
          if (upload_keepalive)
              upload_keepalive->buffer_uploads.recycle(*pool);
      }
      signal->signal();
    });
    if (route().lost()) {
        item->buffer_uploads.recycle(*upload_pool_);
        return false;
    }
    work.commands->commit();
    test_checkpoints_.before_publication.pause();
    return true;
}

bool device::drain(const wait_budget& budget) {
    std::optional<gpu::measured_wait> waiting;
    return drain(budget, waiting);
}

bool device::drain(const wait_budget& budget, std::optional<gpu::measured_wait>& waiting) {
    // A bounded wait gives up on a busy gate, which a lost device must not answer with.
    route().require_live();
    std::vector<std::shared_ptr<submission>> prefix;
    {
        const submission_turn turn(*this, budget.bounded());
        if (!turn)
            return false;
        submissions retired;
        std::unique_lock lock(state_, std::defer_lock);
        if (budget.bounded()) {
            if (!lock.try_lock())
                return false;
        } else {
            lock.lock();
        }

        route().require_live();
        prefix.reserve(pending_.size() + (setup_.work ? 1u : 0u));
        auto setup = reserve_setup(retired, budget.bounded());
        if (!setup)
            return false;
        const auto through = completed_value();
        for (const auto& item : pending_)
            if (item->value > through)
                prefix.push_back(item);
        lock.unlock();
        commit_setup(std::move(*setup));
    }
    if (!waiting && !prefix.empty() && !budget.polls())
        waiting.emplace(counters_ != nullptr ? &counters_->drains : nullptr);
    for (const auto& item : prefix) {
        if (!budget.wait(*item->completion, route())) {
            route().require_live();
            return false;
        }
    }
    waiting.reset();

    submissions retired;
    std::unique_lock lock(state_, std::defer_lock);
    if (budget.bounded()) {
        if (!lock.try_lock())
            return false;
    } else {
        lock.lock();
    }
    route().require_live();
    const auto admission = readback_admission(budget.bounded());
    if (!admission)
        return false;
    retire_completed(retired);
    return true;
}

void device::wait_for(const std::shared_ptr<submission>& item) const {
    if (item)
        static_cast<void>(wait_budget(infinite_wait).wait(*item->completion, route()));
    route().require_live();
}

// The caller rechecks its condition under the lock, which this releases while it waits.
void device::await_completion(std::unique_lock<std::mutex>& state, uint64_t value) {
    if (value > submitted_) {
        test_checkpoints_.waiting_for_publication.signal();
        publication_changed_.wait(state, [&] { return value <= submitted_ || route().lost(); });
        route().require_live();
        return;
    }
    auto earliest = *std::ranges::find_if(pending_, [this](const auto& item) { return item->value > completed_; });
    state.unlock();
    wait_for(earliest);
    earliest.reset();
    state.lock();
}

// A window reserves the segment for one recording. Without one, a submitted list can still read what the front writes.
void device::await_uniform_segment(const recording& work, std::unique_lock<std::mutex>& state) {
    if (work.reservation)
        return;
    const auto blocking_value = [&]() -> uint64_t {
        if (segment_owner_[work.segment] <= completed_value())
            return 0;
        for (const auto& write : work.front.writes())
            if (const auto busy = conflicting_work(write.target))
                return busy->value;
        return 0;
    };
    std::optional<gpu::measured_wait> stall;
    while (const auto value = blocking_value()) {
        if (!stall)
            stall.emplace(counters_ != nullptr ? &counters_->stalls : nullptr);
        await_completion(state, value);
    }
}

uint32_t device::claim_segment(recording& work) {
    std::list<uniform_patch> applied;
    std::unique_lock lock(state_);
    auto segment = next_segment_;
    if (window_) {
        while (!segment_reservations_[segment].expired()) {
            segment = (segment + 1) % frames_in_flight_;
            if (segment == next_segment_)
                gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_WINDOW_QUEUE_BUSY,
                            "All Metal window recording segments are reserved", owner_);
        }
        work.reservation = std::make_shared<segment_reservation>();
        segment_reservations_[segment] = work.reservation;
    }
    next_segment_ = (segment + 1) % frames_in_flight_;
    std::optional<gpu::measured_wait> stall;
    // Segment admission and patch replay share the contiguous completion cutoff.
    while (segment_owner_[segment] > completed_value()) {
        if (!stall)
            stall.emplace(counters_ != nullptr ? &counters_->stalls : nullptr);
        await_completion(lock, segment_owner_[segment]);
    }
    stall.reset();
    route().require_live();
    apply_patches(segment, applied);
    work.claim.emplace(unsubmitted_, segment);
    current_segment_ = segment;
    return segment;
}

} // namespace khaoz::metal
