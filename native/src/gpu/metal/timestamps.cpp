#include "timestamps.hpp"
#include "api.hpp"

#include <algorithm>
#include <bit>
#include <cmath>
#include <limits>

namespace khaoz::metal {
namespace {

auto sample_buffer(MTL::Device& adapter, MTL::CounterSet& set, uint32_t count) {
    const auto description = NS::TransferPtr(MTL::CounterSampleBufferDescriptor::alloc()->init());
    if (!description)
        return NS::SharedPtr<MTL::CounterSampleBuffer>{};
    description->setCounterSet(&set);
    description->setStorageMode(MTL::StorageModeShared);
    description->setSampleCount(count);
    NS::Error* error{};
    return NS::TransferPtr(adapter.newCounterSampleBuffer(description.get(), &error));
}

template <class T> auto require(T resource, const char* operation) {
    if (!resource)
        gpu::refuse_driver(KHAOZ_ERROR_INTERNAL, KHAOZ_GPU_REASON_DRIVER, "Metal could not create a timestamp resource",
                           0, operation);
    return resource;
}

void require_support(const timestamp_support& support, khaoz_gpu_handle subject) {
    if (!support.usable())
        gpu::refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_TIMESTAMP_UNAVAILABLE,
                    "Metal has no usable timestamp sample buffer", subject);
}

} // namespace

timestamp_support timestamp_support::probe(MTL::Device& adapter) {
    timestamp_support support;
    support.stage_boundary = adapter.supportsCounterSampling(MTL::CounterSamplingPointAtStageBoundary);
    const auto* sets = adapter.counterSets();
    if (sets == nullptr || MTL::CommonCounterSetTimestamp == nullptr || MTL::CommonCounterTimestamp == nullptr)
        return support;
    if (sets->count() > max_sets) {
        support.status = KHAOZ_GPU_DIAGNOSTIC_INVALID;
        return support;
    }
    for (NS::UInteger i = 0; i < sets->count(); ++i) {
        auto* set = sets->object<MTL::CounterSet>(i);
        if (set == nullptr || set->name() == nullptr || !set->name()->isEqualToString(MTL::CommonCounterSetTimestamp))
            continue;
        const auto* counters = set->counters();
        if (counters == nullptr)
            continue;
        if (counters->count() > max_counters_per_set) {
            support.status = KHAOZ_GPU_DIAGNOSTIC_INVALID;
            return support;
        }
        for (NS::UInteger j = 0; j < counters->count(); ++j) {
            const auto* counter = counters->object<MTL::Counter>(j);
            if (counter == nullptr || counter->name() == nullptr ||
                !counter->name()->isEqualToString(MTL::CommonCounterTimestamp))
                continue;
            if ((support.stage_boundary || adapter.supportsCounterSampling(MTL::CounterSamplingPointAtBlitBoundary)) &&
                sample_buffer(adapter, *set, 1)) {
                support.set = NS::RetainPtr(set);
                support.status = KHAOZ_GPU_DIAGNOSTIC_AVAILABLE;
            }
            return support;
        }
    }
    return support;
}

timestamp_pool::timestamp_pool(MTL::Device& adapter, const timestamp_support& support, uint32_t count,
                               const timestamp_test_checkpoints& checkpoints)
    : gpu::timestamp_pool(count),
      samples_(require(sample_buffer(adapter, *support.set.get(), count), "Timestamp.SampleBuffer")),
      result_(require(
          NS::TransferPtr(adapter.newBuffer(uint64_t{count} * sizeof(uint64_t), MTL::ResourceStorageModeShared)),
          "Timestamp.ResultBuffer")),
      source_(require(NS::TransferPtr(adapter.newBuffer(4, MTL::ResourceStorageModeShared)), "Timestamp.MarkerBuffer")),
      destination_(
          require(NS::TransferPtr(adapter.newBuffer(4, MTL::ResourceStorageModeShared)), "Timestamp.MarkerBuffer")),
      event_(require(NS::TransferPtr(adapter.newSharedEvent()), "Timestamp.Event")), ticks_(count) {
    static_cast<void>(require(result_->contents(), "Timestamp.ResultContents"));
    if (!support.stage_boundary)
        return;
    boundaries_.reserve(count);
    for (uint32_t index = 0; index < count; ++index) {
        checkpoints.descriptor_requested.signal();
        auto pass = require(NS::TransferPtr(MTL::BlitPassDescriptor::alloc()->init()), "Timestamp.BoundaryDescriptor");
        auto* attachment = pass->sampleBufferAttachments()->object(0);
        attachment->setSampleBuffer(samples_.get());
        attachment->setStartOfEncoderSampleIndex(MTL::CounterDontSample);
        attachment->setEndOfEncoderSampleIndex(index);
        boundaries_.push_back(std::move(pass));
    }
}

void timestamp_pool::count_memory(const std::shared_ptr<gpu::memory_ledger>& ledger) {
    const std::array buffers{result_.get(), source_.get(), destination_.get()};
    std::ranges::transform(buffers, memory_.begin(), [&](const auto* storage) {
        return gpu::memory_lease{ledger, {.capacity = storage->length()}};
    });
}

void timestamp_pool::begin(MTL::Device& adapter, const gpu::timestamp_record_request& request,
                           std::shared_ptr<timestamp_submission> submission) {
    adapter.sampleTimestamps(&cpu_start_, &gpu_start_);
    submission_ = std::move(submission);
    batch_ = {request.target.commands, request.recording_id, request.value, 0, gpu::timestamp_phase::recording, false};
    period_bits_ = 0;
}

void timestamp_pool::write(MTL::CommandBuffer& commands) {
    if (boundary_ > std::numeric_limits<uint64_t>::max() - 2)
        gpu::refuse(KHAOZ_ERROR_FAULTED, KHAOZ_GPU_REASON_DEVICE_STATE, "The Metal timestamp event is exhausted");
    const auto before = ++boundary_;
    const auto after = ++boundary_;
    const auto* pass = boundaries_.empty() ? nullptr : boundaries_[batch_.next].get();
    commands.encodeSignalEvent(event_.get(), before);
    commands.encodeWait(event_.get(), before);
    auto* encoder = require(pass != nullptr ? commands.blitCommandEncoder(pass) : commands.blitCommandEncoder(),
                            "Timestamp.BlitEncoder");
    encoder->copyFromBuffer(source_.get(), 0, destination_.get(), 0, 4);
    if (pass == nullptr)
        encoder->sampleCountersInBuffer(samples_.get(), batch_.next, true);
    encoder->endEncoding();
    commands.encodeSignalEvent(event_.get(), after);
    commands.encodeWait(event_.get(), after);
    ++batch_.next;
}

void timestamp_pool::end(MTL::CommandBuffer& commands) {
    auto* encoder = require(commands.blitCommandEncoder(), "Timestamp.BlitEncoder");
    encoder->resolveCounters(samples_.get(), NS::Range::Make(0, batch_.count), result_.get(), 0);
    encoder->endEncoding();
    batch_.phase = gpu::timestamp_phase::pending;
}

gpu::timestamp_read timestamp_pool::cached() const noexcept {
    if (batch_.phase != gpu::timestamp_phase::terminal)
        return {KHAOZ_GPU_TIMESTAMP_PENDING};
    if (period_bits_ == 0)
        return {KHAOZ_GPU_TIMESTAMP_INVALID};
    return {KHAOZ_GPU_TIMESTAMP_READY, std::span{ticks_}.first(batch_.count), period_bits_};
}

gpu::timestamp_read timestamp_pool::read(const timestamp_read_context& context) {
    MTL::Timestamp cpu_end{}, gpu_end{};
    context.adapter.sampleTimestamps(&cpu_end, &gpu_end);
    context.checkpoints.clock_sampled.pause();
    context.completion.require_live();
    batch_.phase = gpu::timestamp_phase::terminal;
    if (cpu_end <= cpu_start_ || gpu_end <= gpu_start_)
        return cached();

    context.checkpoints.counter_read.signal();
    const auto* contents = static_cast<const uint64_t*>(result_->contents());
    if (contents == nullptr)
        return cached();
    const std::span raw{contents, batch_.count};
    if (!std::ranges::is_sorted(raw) || raw.front() < gpu_start_ || raw.back() > gpu_end || raw.front() == 0 ||
        raw.back() == MTL::CounterErrorValue)
        return cached();

    const auto period = static_cast<double>(cpu_end - cpu_start_) / static_cast<double>(gpu_end - gpu_start_);
    if (!std::isfinite(period) || period <= 0)
        return cached();
    std::ranges::transform(raw, ticks_.begin(), [base = raw.front()](uint64_t tick) { return tick - base; });
    period_bits_ = std::bit_cast<uint64_t>(period);
    return cached();
}

khaoz_gpu_handle device::create_timestamp_pool(gpu::timestamp_pool_request request) {
    require_call(request.owner);
    route().require_live();
    require_support(timestamps_, request.owner);
    const auto autorelease = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
    auto pool = std::make_shared<timestamp_pool>(adapter(), timestamps_, request.capacity, timestamp_checkpoints_);
    pool->count_memory(memory());
    route().require_live();
    return gpu::registry().add(request.owner, KHAOZ_GPU_KIND_TIMESTAMP_POOL,
                               std::static_pointer_cast<gpu::timestamp_pool>(pool));
}

gpu::timestamp_recording_info device::inspect_timestamp_recording(gpu::timestamp_recording_target target) {
    require_call(target.owner);
    route().require_live();
    const auto list = list_for(target.owner, target.commands);
    const auto& work = list->require_recording(target.commands);
    require_support(timestamps_, target.commands);
    return {.id = list->recording_id,
            .tail_armed = work.timestamps && work.timestamps->tail.has_value(),
            .tail_precedes_recording_check = true};
}

void device::record_timestamps(const gpu::timestamp_record_request& request) {
    require_call(request.target.owner);
    route().require_live();
    const auto list = list_for(request.target.owner, request.target.commands);
    auto& work = list->require_recording(request.target.commands);
    const auto autorelease = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
    const auto pool = std::static_pointer_cast<timestamp_pool>(request.pool);
    switch (request.operation) {
    case KHAOZ_GPU_TIMESTAMP_BEGIN: {
        if (!work.timestamps)
            work.timestamps = std::make_shared<timestamp_recording>();
        work.timestamps->pools.push_back(pool);
        pool->begin(adapter(), request, work.timestamps->submission);
        const std::lock_guard lock(state_);
        gpu::registry().inspect(request.target.owner, request.pool_token, KHAOZ_GPU_KIND_TIMESTAMP_POOL);
        gpu::registry().set_timestamp_batch_state(request.pool_token, request.value, false);
        break;
    }
    case KHAOZ_GPU_TIMESTAMP_WRITE:
        work.close_encoders();
        pool->write(work.buffer());
        break;
    case KHAOZ_GPU_TIMESTAMP_END: {
        work.close_encoders();
        pool->end(work.buffer());
        const std::lock_guard lock(state_);
        gpu::registry().end_timestamp_batch_if_live(request.pool_token, pool->snapshot().count);
        break;
    }
    case KHAOZ_GPU_TIMESTAMP_ARM_FINAL:
        work.timestamps->tail = timestamp_tail{pool, request.pool_token};
        pool->arm();
        break;
    }
}

void device::finish_timestamp_tail(recording& work) {
    if (!work.timestamps || !work.timestamps->tail)
        return;
    const auto& tail = *work.timestamps->tail;
    tail.pool->write(work.buffer());
    tail.pool->end(work.buffer());
    const std::lock_guard lock(state_);
    gpu::registry().end_timestamp_batch_if_live(tail.token, tail.pool->snapshot().count);
}

gpu::timestamp_read device::try_resolve_timestamps(const gpu::timestamp_poll_request& request) {
    route().require_live();
    auto& pool = static_cast<timestamp_pool&>(*request.pool);
    const auto cached = pool.cached();
    if (cached.status != KHAOZ_GPU_TIMESTAMP_PENDING)
        return cached;
    const auto fence = gpu::registry().try_get<metal::fence>(request.owner, request.fence, KHAOZ_GPU_KIND_FENCE);
    if (!fence)
        return {KHAOZ_GPU_TIMESTAMP_PENDING};
    std::unique_lock lock(state_, std::try_to_lock);
    const auto target = fence->target.load();
    if (!lock || target == 0 || target != pool.submitted_at() || target > ready_value())
        return {KHAOZ_GPU_TIMESTAMP_PENDING};
    lock.unlock();
    route().require_live();
    const auto result = pool.read({adapter(), route(), timestamp_checkpoints_});
    route().require_live();
    return result;
}

} // namespace khaoz::metal
