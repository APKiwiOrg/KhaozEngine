#pragma once

#include "khaoz/khaoz_gpu.h"

#include <exception>
#include <memory>
#include <span>
#include <vector>

namespace khaoz::gpu {

enum class timestamp_phase : uint8_t { idle, recording, pending, terminal };

struct timestamp_batch {
    khaoz_gpu_handle commands{};
    uint64_t recording{};
    uint32_t count{};
    uint32_t next{};
    timestamp_phase phase{};
    bool tail_armed{};
};

class timestamp_pool {
  public:
    explicit timestamp_pool(uint32_t count) : capacity(count) {}
    virtual ~timestamp_pool() = default;
    timestamp_pool(const timestamp_pool&) = delete;
    timestamp_pool& operator=(const timestamp_pool&) = delete;
    virtual timestamp_batch snapshot() const noexcept = 0;
    const uint32_t capacity;
};

struct timestamp_recording_info {
    uint64_t id;
    bool tail_armed;
    bool tail_precedes_recording_check{};
};

struct timestamp_pool_request {
    khaoz_gpu_handle owner;
    uint32_t capacity;
};

struct timestamp_recording_target {
    khaoz_gpu_handle owner;
    khaoz_gpu_handle commands;
};

struct timestamp_record_request {
    timestamp_recording_target target;
    khaoz_gpu_handle pool_token;
    std::shared_ptr<timestamp_pool> pool;
    uint64_t recording_id;
    khaoz_gpu_timestamp_operation operation;
    uint32_t value;
};

void validate_timestamp_marker(const timestamp_record_request& marker, const timestamp_batch& batch,
                               timestamp_recording_info recording);

struct timestamp_poll_request {
    khaoz_gpu_handle owner;
    khaoz_gpu_handle pool_token;
    std::shared_ptr<timestamp_pool> pool;
    khaoz_gpu_handle fence;
    uint32_t count;
};

struct timestamp_read {
    khaoz_gpu_timestamp_status status;
    std::span<const uint64_t> ticks{};
    uint64_t period_bits{};
};

struct diagnostic_request {
    khaoz_gpu_handle owner;
    khaoz_gpu_handle pipeline;
    khaoz_gpu_diagnostic_read_kind kind;
    uint32_t byte_capacity;
    uint32_t max_executables;
    uint32_t max_statistics_per_executable;
    uint32_t max_total_statistics;
    uint32_t max_text_utf8_bytes;
    uint32_t max_compiler_flags_utf8_bytes;
    uint32_t max_enumeration_attempts;
    bool include_partial{};
};

struct diagnostic_read {
    khaoz_gpu_diagnostic_status status;
    khaoz_gpu_diagnostic_reason reason;
    std::vector<uint8_t> bytes{};
    uint32_t required_bytes{};
    khaoz_gpu_compiler_read_counts counts{};
    std::exception_ptr driver_failure{};
};

} // namespace khaoz::gpu
