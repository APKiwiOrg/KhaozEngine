#include "device.hpp"

#include <algorithm>

namespace khaoz::metal {

device::submission_turn::submission_turn(device& owner, bool bounded) : owner_(owner) {
    std::unique_lock lock(owner_.state_, std::defer_lock);
    if (bounded) {
        if (!lock.try_lock() || owner_.submitting_)
            return;
    } else {
        lock.lock();
        owner_.submit_available_.wait(lock, [&] { return !owner_.submitting_; });
    }
    entered_ = owner_.submitting_ = true;
}

device::submission_turn::~submission_turn() {
    if (!entered_)
        return;
    {
        std::lock_guard lock(owner_.state_);
        owner_.submitting_ = false;
    }
    owner_.submit_available_.notify_all();
}

uint64_t device::completed_value() noexcept {
    for (const auto& item : pending_) {
        if (!item->published || !item->completion->ready())
            break;
        completed_ = item->value;
    }
    return completed_;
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
    if (!route().lost())
        flush_setup_under_turn();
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
    if (submitted_ == std::numeric_limits<uint64_t>::max())
        gpu::refuse(KHAOZ_ERROR_FAULTED, KHAOZ_GPU_REASON_DEVICE_STATE, "The Metal submission sequence is exhausted");

    auto item = std::make_shared<submission>(submitted_ + 1);
    {
        std::lock_guard lock(state_);
        for (std::size_t i = 0; i < fences.size(); ++i) {
            if (fences[i]->target != 0)
                gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_FENCE_BUSY,
                            "The Metal completion fence must be reset before submission", fence_ids[i]);
            if (std::find(fence_ids.begin(), fence_ids.begin() + static_cast<std::ptrdiff_t>(i), fence_ids[i]) !=
                fence_ids.begin() + static_cast<std::ptrdiff_t>(i))
                gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_FENCE_BUSY,
                            "The Metal completion fence appears twice", fence_ids[i]);
        }
        for (const auto& use : list.work->uses)
            require_gpu_access(use);
        retire_completed(retired);
        pending_.push_back(item);
        work = std::move(list.work);
        item->uses = std::move(work->uses);
        if (work->tracks_segment)
            segment_owner_[work->segment] = item->value;
    }

    const auto cancel_on_loss = [&] {
        if (!route().lost())
            return false;
        {
            const std::lock_guard lock(state_);
            pending_.pop_back();
            if (work->tracks_segment)
                segment_owner_[work->segment] = 0;
        }
        publication_changed_.notify_all();
        return true;
    };
    if (cancel_on_loss())
        return;
    const auto route = completion_;
    const auto signal = item->completion;
    const auto slot = work->slot;
    work->commands->addCompletedHandler(^(MTL::CommandBuffer* finished) {
      if (route->enabled() && finished->status() == MTL::CommandBufferStatusError) {
          const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
          const auto* error = finished->error();
          route->publish(error == nullptr ? -1 : static_cast<int32_t>(error->code()));
      }
      slot->release();
      signal->signal();
    });
    if (cancel_on_loss())
        return;
    work->commands->commit();

    test_checkpoints_.before_publication.pause();
    {
        std::lock_guard lock(state_);
        item->published = true;
        submitted_ = item->value;
        for (const auto& completion : fences)
            completion->target = item->value;
    }
    publication_changed_.notify_all();
    test_checkpoints_.after_publication.pause();
}

bool device::drain(const wait_budget& budget) {
    std::vector<std::shared_ptr<submission>> prefix;
    while (true) {
        std::unique_lock lock(state_, std::defer_lock);
        if (budget.bounded()) {
            if (!lock.try_lock() || submitting_)
                return false;
        } else {
            lock.lock();
            submit_available_.wait(lock, [&] { return !submitting_; });
        }

        if (setup_pending_.load()) {
            lock.unlock();
            const submission_turn turn(*this, budget.bounded());
            if (!turn)
                return false;
            flush_setup_under_turn();
            continue;
        }
        route().require_live();
        const auto through = completed_value();
        for (const auto& item : pending_)
            if (item->value > through)
                prefix.push_back(item);
        break;
    }
    for (const auto& item : prefix) {
        if (!budget.wait(*item->completion, route())) {
            route().require_live();
            return false;
        }
    }

    submissions retired;
    std::unique_lock lock(state_, std::defer_lock);
    if (budget.bounded()) {
        if (!lock.try_lock())
            return false;
    } else {
        lock.lock();
    }
    route().require_live();
    retire_completed(retired);
    return true;
}

void device::wait_for(const std::shared_ptr<submission>& item) const {
    if (item)
        static_cast<void>(wait_budget(infinite_wait).wait(*item->completion, route()));
    route().require_live();
}

uint32_t device::claim_segment() {
    std::shared_ptr<submission> previous;
    std::list<uniform_patch> applied;
    std::unique_lock lock(state_);
    const auto segment = next_segment_;
    next_segment_ = (next_segment_ + 1) % frames_in_flight_;
    // Segment admission and patch replay share the contiguous completion cutoff.
    while (segment_owner_[segment] > completed_value()) {
        if (segment_owner_[segment] > submitted_) {
            test_checkpoints_.waiting_for_publication.signal();
            publication_changed_.wait(lock, [this, segment] { return segment_owner_[segment] <= submitted_; });
            continue;
        }
        previous = *std::ranges::find_if(pending_, [this](const auto& item) { return item->value > completed_; });
        lock.unlock();
        wait_for(previous);
        previous.reset();
        lock.lock();
    }
    route().require_live();
    apply_patches(segment, applied);
    current_segment_ = segment;
    return segment;
}

} // namespace khaoz::metal
