#include "backend_device.hpp"
#include "dispatch.hpp"
#include "validation_delivery.hpp"

#include <algorithm>
#include <bit>
#include <cmath>
#include <limits>

namespace khaoz::gpu {
namespace {

class timestamp_call {
  public:
    explicit timestamp_call(backend_device* backend) noexcept
        : backend_(backend != nullptr && backend->acquire_timestamp_call() ? backend : nullptr) {}
    ~timestamp_call() {
        if (backend_ != nullptr)
            backend_->release_timestamp_call();
    }
    timestamp_call(const timestamp_call&) = delete;
    timestamp_call& operator=(const timestamp_call&) = delete;
    explicit operator bool() const noexcept { return backend_ != nullptr; }

  private:
    backend_device* backend_;
};

void require_timestamp_call(const timestamp_call& admission, khaoz_gpu_handle owner) {
    if (!admission)
        refuse(KHAOZ_ERROR_FAULTED, KHAOZ_GPU_REASON_DEVICE_STATE, "The GPU device is closing", owner);
}

[[noreturn]] void unavailable(khaoz_gpu_handle token) {
    refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_TIMESTAMP_UNAVAILABLE, "GPU timestamps are unavailable", token);
}

struct batch_refusal {
    uint32_t count{};
    uint32_t index{};
    uint32_t expected{};
    uint64_t recording{};
};

[[noreturn]] void refuse_batch(khaoz_gpu_reason reason, khaoz_gpu_handle pool, const char* diagnostic,
                               batch_refusal fields = {}) {
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(reason);
    details.subject = pool;
    details.required_usage = fields.count;
    details.invalid_value = fields.index;
    details.binding = fields.expected;
    details.limit = fields.recording;
    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, diagnostic};
}

} // namespace

void validate_timestamp_marker(const timestamp_record_request& marker, const timestamp_batch& batch,
                               timestamp_recording_info recording) {
    const auto pool = marker.pool_token;
    const auto value = marker.value;
    if (marker.operation == KHAOZ_GPU_TIMESTAMP_BEGIN) {
        if (value == 0 || value > marker.pool->capacity)
            refuse_batch(KHAOZ_GPU_REASON_RANGE, pool, "Timestamp count exceeds the pool capacity", {.index = value});
        if (batch.phase == timestamp_phase::recording || batch.phase == timestamp_phase::pending)
            refuse_batch(KHAOZ_GPU_REASON_TIMESTAMP_UNRESOLVED, pool, "The timestamp batch is unresolved",
                         {.count = batch.count});
        return;
    }

    const bool arming_again = marker.operation == KHAOZ_GPU_TIMESTAMP_ARM_FINAL && recording.tail_armed;
    if (arming_again && recording.tail_precedes_recording_check)
        refuse_batch(KHAOZ_GPU_REASON_TIMESTAMP_TAIL_ARMED, pool, "The recording already has a final timestamp");
    if (batch.phase != timestamp_phase::recording)
        refuse_batch(KHAOZ_GPU_REASON_TIMESTAMP_NOT_RECORDING, pool, "The timestamp batch is not recording");
    if (batch.commands != marker.target.commands || batch.recording != marker.recording_id)
        refuse_batch(KHAOZ_GPU_REASON_TIMESTAMP_WRONG_RECORDING, pool, "The batch belongs to another recording",
                     {.recording = marker.recording_id});

    const batch_refusal location{batch.count, value, batch.next};
    if (marker.operation == KHAOZ_GPU_TIMESTAMP_ARM_FINAL) {
        if (arming_again)
            refuse_batch(KHAOZ_GPU_REASON_TIMESTAMP_TAIL_ARMED, pool, "The recording already has a final timestamp");
        const auto final_index = batch.count - 1;
        if (value != final_index)
            refuse_batch(KHAOZ_GPU_REASON_TIMESTAMP_FINAL_INDEX, pool, "Expected the final timestamp index",
                         {batch.count, value, final_index});
        if (batch.next != final_index)
            refuse_batch(KHAOZ_GPU_REASON_TIMESTAMP_TAIL_PREFIX, pool, "Write every earlier timestamp index first",
                         location);
        return;
    }

    if (batch.tail_armed)
        refuse_batch(KHAOZ_GPU_REASON_TIMESTAMP_MANUAL_ARMED, pool, "The recording owns the final timestamp");
    if (marker.operation == KHAOZ_GPU_TIMESTAMP_END) {
        if (batch.next != batch.count)
            refuse_batch(KHAOZ_GPU_REASON_TIMESTAMP_INCOMPLETE, pool, "The timestamp batch is incomplete", location);
        return;
    }
    if (value >= batch.count)
        refuse_batch(KHAOZ_GPU_REASON_RANGE, pool, "Timestamp index exceeds the batch", location);
    if (value != batch.next)
        refuse_batch(KHAOZ_GPU_REASON_TIMESTAMP_SEQUENCE, pool, "Timestamp indices must be written in order", location);
}

namespace {

void require_timestamp_device(khaoz_gpu_handle owner) {
    const auto state = registry().inspect(0, owner, KHAOZ_GPU_KIND_DEVICE);
    if (state.has(handle_flag::device_lost))
        refuse_driver(KHAOZ_ERROR_FAULTED, KHAOZ_GPU_REASON_DEVICE_LOST, "The GPU device is lost",
                      std::bit_cast<int32_t>(state.payload()));
    if (state.payload() != 0)
        refuse(KHAOZ_ERROR_FAULTED, KHAOZ_GPU_REASON_DEVICE_STATE, "A previous GPU operation failed", owner);
}

void publish_ticks(const timestamp_read& read, std::span<uint64_t> output, uint32_t count,
                   khaoz_gpu_timestamp_resolve_result& result) {
    if (read.status == KHAOZ_GPU_TIMESTAMP_PENDING)
        return;
    result.status = abi_u32(KHAOZ_GPU_TIMESTAMP_INVALID);
    static_assert(std::numeric_limits<double>::is_iec559 && sizeof(double) == sizeof(uint64_t));
    const auto period = std::bit_cast<double>(read.period_bits);
    if (read.status != KHAOZ_GPU_TIMESTAMP_READY || read.ticks.size() != count || !std::isfinite(period) ||
        period <= 0 || read.ticks.front() != 0 || !std::ranges::is_sorted(read.ticks))
        return;
    std::ranges::copy(read.ticks, output.begin());
    result.status = abi_u32(KHAOZ_GPU_TIMESTAMP_READY);
    result.written_ticks = count;
    result.period_bits = read.period_bits;
}

} // namespace

khaoz_gpu_handle backend_device::create_timestamp_pool(timestamp_pool_request request) {
    require_call(request.owner);
    unavailable(request.owner);
}

timestamp_recording_info backend_device::inspect_timestamp_recording(timestamp_recording_target target) {
    require_call(target.owner);
    unavailable(target.commands);
}

void backend_device::record_timestamps(const timestamp_record_request& request) {
    require_call(request.target.owner);
    unavailable(request.pool_token);
}

timestamp_read backend_device::try_resolve_timestamps(const timestamp_poll_request& request) {
    unavailable(request.pool_token);
}

} // namespace khaoz::gpu

using namespace khaoz::gpu;

khaoz_status KHAOZ_CALL khaoz_gpu_timestamp_pool_create(khaoz_gpu_handle owner,
                                                        const khaoz_gpu_timestamp_pool_desc* input,
                                                        khaoz_gpu_handle* id, khaoz_gpu_refusal* refusal) {
    return call(refusal, [&] {
        validation_delivery::require_outside(owner);
        const auto backend = registry().get<backend_device>(0, owner, KHAOZ_GPU_KIND_DEVICE);
        const timestamp_call admission{backend.get()};
        require_timestamp_call(admission, owner);
        const auto request = descriptor(input);
        auto& token = output(id);
        token = 0;
        if (request.capacity == 0)
            refuse_batch(KHAOZ_GPU_REASON_RANGE, owner, "Timestamp capacity must be positive",
                         {.index = request.capacity});
        token = backend->create_timestamp_pool({owner, request.capacity});
    });
}

// The registry validates both fixed-width handles by kind and owner.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_gpu_commands_timestamps(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                      const khaoz_gpu_timestamp_command_desc* input,
                                                      khaoz_gpu_refusal* refusal) {
    return call(refusal, [&] {
        validation_delivery::require_outside(owner);
        const auto backend = registry().get<backend_device>(0, owner, KHAOZ_GPU_KIND_DEVICE);
        const timestamp_call admission{backend.get()};
        require_timestamp_call(admission, owner);
        registry().inspect(owner, commands, KHAOZ_GPU_KIND_COMMANDS);
        const auto request = descriptor(input);
        if (request.operation > abi_u32(KHAOZ_GPU_TIMESTAMP_ARM_FINAL) ||
            (request.operation == abi_u32(KHAOZ_GPU_TIMESTAMP_END) && request.value != 0))
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT, "Invalid timestamp command",
                   commands);

        const timestamp_recording_target list{owner, commands};
        const auto recording = backend->inspect_timestamp_recording(list);
        if (recording.id == 0)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_NOT_RECORDING, "The command list is not recording",
                   commands);
        const auto pool = registry().get<timestamp_pool>(owner, request.pool, KHAOZ_GPU_KIND_TIMESTAMP_POOL);
        const timestamp_record_request marker{list,
                                              request.pool,
                                              pool,
                                              recording.id,
                                              static_cast<khaoz_gpu_timestamp_operation>(request.operation),
                                              request.value};
        validate_timestamp_marker(marker, pool->snapshot(), recording);
        backend->record_timestamps(marker);
    });
}

// The registry validates both fixed-width handles by kind and owner.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_gpu_timestamp_try_resolve(khaoz_gpu_handle owner, khaoz_gpu_handle id,
                                                        const khaoz_gpu_timestamp_resolve_desc* input,
                                                        khaoz_gpu_timestamp_resolve_result* output_record,
                                                        khaoz_gpu_refusal* refusal) {
    return call(refusal, [&] {
        validation_delivery::require_outside(owner);
        require_timestamp_device(owner);
        const auto state = registry().inspect(owner, id, KHAOZ_GPU_KIND_TIMESTAMP_POOL);
        const auto request = descriptor(input);
        static_cast<void>(descriptor(output_record));
        const auto count = state.payload();
        if (!state.has(handle_flag::timestamp_batch_ended) || count == 0)
            refuse_batch(KHAOZ_GPU_REASON_TIMESTAMP_NOT_ENDED, id, "End a timestamp batch before resolving it",
                         {.count = count});
        if (request.tick_capacity < count)
            refuse_batch(KHAOZ_GPU_REASON_TIMESTAMP_OUTPUT, id, "The destination cannot hold the batch",
                         {.index = request.tick_capacity, .recording = count});
        require_data(request.ticks, request.tick_capacity);
        registry().inspect(owner, request.fence, KHAOZ_GPU_KIND_FENCE);
        khaoz_gpu_timestamp_resolve_result result{sizeof(result), KHAOZ_GPU_DESCRIPTOR_VERSION,
                                                  KHAOZ_GPU_TIMESTAMP_PENDING, 0, 0};
        const auto backend = registry().try_get<backend_device>(0, owner, KHAOZ_GPU_KIND_DEVICE);
        const timestamp_call admission{backend.get()};
        const auto pool =
            admission ? registry().try_get<timestamp_pool>(owner, id, KHAOZ_GPU_KIND_TIMESTAMP_POOL) : nullptr;
        const auto read = pool != nullptr ? backend->try_resolve_timestamps({owner, id, pool, request.fence, count})
                                          : timestamp_read{KHAOZ_GPU_TIMESTAMP_PENDING};
        require_timestamp_device(owner);
        publish_ticks(read, {request.ticks, request.tick_capacity}, count, result);
        *output_record = result;
    });
}
