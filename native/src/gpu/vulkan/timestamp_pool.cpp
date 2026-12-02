#include "dispatch.hpp"

#include <algorithm>
#include <bit>
#include <cmath>
#include <limits>

namespace khaoz::vulkan {

struct timestamp_submission {
    uint64_t completion{};
};

class vulkan_timestamp_pool final : public gpu::timestamp_pool {
  public:
    vulkan_timestamp_pool(device& owner, uint32_t count)
        : timestamp_pool(count), owner_(owner), samples_(count), ticks_(count) {
        auto desc = info<VkQueryPoolCreateInfo>(VK_STRUCTURE_TYPE_QUERY_POOL_CREATE_INFO);
        desc.queryType = VK_QUERY_TYPE_TIMESTAMP;
        desc.queryCount = count;
        check(owner_.api.vkCreateQueryPool(owner_.handle, &desc, nullptr, &handle_),
              {"vkCreateQueryPool", "Could not allocate a timestamp query pool"});
    }

    ~vulkan_timestamp_pool() override { owner_.api.vkDestroyQueryPool(owner_.handle, handle_, nullptr); }

    gpu::timestamp_batch snapshot() const noexcept override { return batch_; }

    void begin(const gpu::timestamp_record_request& marker, const std::shared_ptr<timestamp_submission>& submission) {
        batch_ = {marker.target.commands, marker.recording_id, marker.value, 0, gpu::timestamp_phase::recording, false};
        submission_ = submission;
        period_bits_ = 0;
        result_ = KHAOZ_GPU_TIMESTAMP_PENDING;
    }

    void reset(VkCommandBuffer commands, uint32_t count) const {
        owner_.api.vkCmdResetQueryPool(commands, handle_, 0, count);
    }

    void write(VkCommandBuffer commands, uint32_t index) const {
        owner_.api.vkCmdWriteTimestamp2(commands, VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT, handle_, index);
    }

    void written() noexcept { ++batch_.next; }
    void arm() noexcept { batch_.tail_armed = true; }
    void end(khaoz_gpu_handle token) noexcept {
        batch_.phase = gpu::timestamp_phase::pending;
        batch_.tail_armed = false;
        gpu::registry().end_timestamp_batch_if_live(token, batch_.count);
    }

    uint64_t completion() const noexcept { return submission_->completion; }

    gpu::timestamp_read cached() const noexcept {
        if (result_ == KHAOZ_GPU_TIMESTAMP_READY)
            return {result_, std::span{ticks_}.first(batch_.count), period_bits_};
        return {result_};
    }

    gpu::timestamp_read read() {
        auto active = std::span{samples_}.first(batch_.count);
        const auto flags = gpu::abi_u32(VK_QUERY_RESULT_64_BIT) | gpu::abi_u32(VK_QUERY_RESULT_WITH_AVAILABILITY_BIT);
        const auto result = owner_.api.vkGetQueryPoolResults(
            owner_.handle, handle_, 0, batch_.count, active.size_bytes(), active.data(), sizeof(query_sample), flags);
        if (result == VK_NOT_READY)
            return {KHAOZ_GPU_TIMESTAMP_PENDING};
        owner_.queue_check(result, {"vkGetQueryPoolResults", "Could not read the timestamp batch"});
        owner_.require_live();
        if (std::ranges::any_of(active, [](const auto& sample) { return sample.available == 0; }))
            return {KHAOZ_GPU_TIMESTAMP_PENDING};
        result_ = normalize(active) ? KHAOZ_GPU_TIMESTAMP_READY : KHAOZ_GPU_TIMESTAMP_INVALID;
        period_bits_ = std::bit_cast<uint64_t>(static_cast<double>(owner_.physical.properties.limits.timestampPeriod));
        batch_.phase = gpu::timestamp_phase::terminal;
        return cached();
    }

  private:
    struct query_sample {
        uint64_t value;
        uint64_t available;
    };

    bool normalize(std::span<const query_sample> active) noexcept {
        const auto bits = owner_.physical.timestamp_valid_bits;
        constexpr auto widest = std::numeric_limits<uint64_t>::max();
        const uint64_t mask = bits == 64 ? widest : (uint64_t{1} << bits) - 1;
        uint64_t elapsed{};
        ticks_.front() = 0;
        for (size_t index = 1; index < active.size(); ++index) {
            const auto delta = (active[index].value - active[index - 1].value) & mask;
            if (delta > widest - elapsed)
                return false;
            elapsed += delta;
            ticks_[index] = elapsed;
        }
        return true;
    }

    device& owner_;
    std::vector<query_sample> samples_;
    std::vector<uint64_t> ticks_;
    std::shared_ptr<timestamp_submission> submission_;
    VkQueryPool handle_{};
    gpu::timestamp_batch batch_{};
    uint64_t period_bits_{};
    khaoz_gpu_timestamp_status result_{KHAOZ_GPU_TIMESTAMP_PENDING};
};

namespace {

void require_timestamp_support(const device& owner, khaoz_gpu_handle subject) {
    if (!owner.timestamps_supported())
        gpu::refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_TIMESTAMP_UNAVAILABLE, "GPU timestamps are unavailable",
                    subject);
}

class timestamp_encoding {
  public:
    explicit timestamp_encoding(command_list& list) : list_(list) { list_.encoding_timestamps = true; }
    ~timestamp_encoding() { list_.encoding_timestamps = false; }
    timestamp_encoding(const timestamp_encoding&) = delete;
    timestamp_encoding& operator=(const timestamp_encoding&) = delete;

  private:
    command_list& list_;
};

} // namespace

bool device::timestamps_supported() const noexcept {
    const auto period = physical.properties.limits.timestampPeriod;
    return physical.timestamp_valid_bits > 0 && physical.timestamp_valid_bits <= 64 && std::isfinite(period) &&
           period > 0;
}

khaoz_gpu_handle device::create_timestamp_pool(gpu::timestamp_pool_request request) {
    const deliver_validation_on_exit delivery{*this};
    std::unique_lock lock(mutex);
    require_live();
    require_timestamp_support(*this, request.owner);
    khaoz_gpu_handle token{};
    translate_device_loss(*this, [&] {
        auto pool = create_child_unlocked(
            *this, lock, [&] { return std::make_shared<vulkan_timestamp_pool>(*this, request.capacity); });
        token = publish_child(*this, lock, std::move(pool), [&](const auto& child) {
            std::shared_ptr<gpu::timestamp_pool> shared = child;
            return gpu::registry().add(request.owner, KHAOZ_GPU_KIND_TIMESTAMP_POOL, std::move(shared));
        });
    });
    return token;
}

gpu::timestamp_recording_info device::inspect_timestamp_recording(gpu::timestamp_recording_target target) {
    std::lock_guard lock(mutex);
    require_live();
    const auto list = commands_for(target.owner, target.commands);
    require_recording(*list, target.commands);
    require_timestamp_support(*this, target.commands);
    return {list->recording_id, list->active->timestamp_tail_armed()};
}

void device::record_timestamps(const gpu::timestamp_record_request& request) {
    const deliver_validation_on_exit delivery{*this};
    std::shared_ptr<command_list> list;
    std::unique_lock lock(mutex);
    require_live();
    list = commands_for(request.target.owner, request.target.commands);
    require_recording(*list, request.target.commands);
    if (list->recording_id != request.recording_id)
        gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_TIMESTAMP_WRONG_RECORDING,
                    "The command recording has changed", request.target.commands);
    gpu::registry().inspect(request.target.owner, request.pool_token, KHAOZ_GPU_KIND_TIMESTAMP_POOL);
    const auto pool = std::static_pointer_cast<vulkan_timestamp_pool>(request.pool);
    auto& work = *list->active;
    gpu::validate_timestamp_marker(request, pool->snapshot(), work.timestamp_tail_armed());
    switch (request.operation) {
    case KHAOZ_GPU_TIMESTAMP_BEGIN:
    case KHAOZ_GPU_TIMESTAMP_WRITE: {
        if (request.operation == KHAOZ_GPU_TIMESTAMP_BEGIN)
            work.begin_timestamps(pool, request);
        const timestamp_encoding encoding{*list};
        while_unlocked(lock, [&] {
            work.prepare_timestamp_write();
            if (request.operation == KHAOZ_GPU_TIMESTAMP_BEGIN)
                pool->reset(work.commands, request.value);
            else
                pool->write(work.commands, request.value);
        });
        require_live();
        gpu::registry().inspect(request.target.owner, request.pool_token, KHAOZ_GPU_KIND_TIMESTAMP_POOL);
        if (request.operation == KHAOZ_GPU_TIMESTAMP_BEGIN)
            gpu::registry().set_timestamp_batch_state(request.pool_token, request.value, false);
        else
            pool->written();
        break;
    }
    case KHAOZ_GPU_TIMESTAMP_END:
        pool->end(request.pool_token);
        break;
    case KHAOZ_GPU_TIMESTAMP_ARM_FINAL:
        work.arm_timestamp_tail(pool, request.pool_token);
        pool->arm();
        break;
    }
}

gpu::timestamp_read device::try_resolve_timestamps(const gpu::timestamp_poll_request& request) {
    const deliver_validation_on_exit delivery{*this, true};
    std::unique_lock lock(mutex, std::try_to_lock);
    if (!lock)
        return {KHAOZ_GPU_TIMESTAMP_PENDING};
    require_live();
    const auto fence =
        gpu::registry().try_get<khaoz::vulkan::fence>(request.owner, request.fence, KHAOZ_GPU_KIND_FENCE);
    if (fence == nullptr)
        return {KHAOZ_GPU_TIMESTAMP_PENDING};
    auto& pool = static_cast<vulkan_timestamp_pool&>(*request.pool);
    const auto cached = pool.cached();
    if (cached.status != KHAOZ_GPU_TIMESTAMP_PENDING)
        return cached;
    const auto completion = fence->completion;
    if (completion == 0 || pool.completion() != completion)
        return {KHAOZ_GPU_TIMESTAMP_PENDING};
    const active_operation active{*this};
    lock.unlock();
    if (poll() < completion)
        return {KHAOZ_GPU_TIMESTAMP_PENDING};
    require_live();
    return pool.read();
}

void recording::begin_timestamps(const std::shared_ptr<vulkan_timestamp_pool>& pool,
                                 const gpu::timestamp_record_request& marker) {
    if (timestamp_submission_ == nullptr)
        timestamp_submission_ = std::make_shared<timestamp_submission>();
    retain(pool);
    pool->begin(marker, timestamp_submission_);
}

void recording::arm_timestamp_tail(const std::shared_ptr<vulkan_timestamp_pool>& pool, khaoz_gpu_handle token) {
    timestamp_tail_ = pool;
    timestamp_tail_token_ = token;
}

void recording::end(std::unique_lock<std::mutex>& lock) {
    owner_.while_unlocked(lock, [&] {
        prepare_end();
        timestamp_tail_->write(commands, timestamp_tail_->snapshot().next);
        seal();
    });
    owner_.require_live();
    timestamp_tail_->written();
    timestamp_tail_->end(timestamp_tail_token_);
}

void recording::submit_timestamps(uint64_t completion) noexcept {
    if (timestamp_submission_ != nullptr)
        timestamp_submission_->completion = completion;
}

} // namespace khaoz::vulkan
