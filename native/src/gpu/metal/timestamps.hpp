#pragma once

#include "gpu/memory_ledger.hpp"
#include "gpu/query_contract.hpp"
#include "test_checkpoint.hpp"

#include <Metal/Metal.hpp>

#include <array>
#include <atomic>
#include <optional>

namespace khaoz::metal {

struct timestamp_support {
    static constexpr NS::UInteger max_sets = 64;
    static constexpr NS::UInteger max_counters_per_set = 256;

    static timestamp_support probe(MTL::Device& adapter);

    NS::SharedPtr<MTL::CounterSet> set;
    khaoz_gpu_diagnostic_status status{KHAOZ_GPU_DIAGNOSTIC_UNSUPPORTED};
    bool stage_boundary{};
    bool usable() const noexcept { return status == KHAOZ_GPU_DIAGNOSTIC_AVAILABLE; }
};

using timestamp_submission = std::atomic_uint64_t;

class completion_route;

struct timestamp_read_context {
    MTL::Device& adapter;
    const completion_route& completion;
    const timestamp_test_checkpoints& checkpoints;
};

class timestamp_pool final : public gpu::timestamp_pool {
  public:
    timestamp_pool(MTL::Device& adapter, const timestamp_support& support, uint32_t count,
                   const timestamp_test_checkpoints& checkpoints);

    gpu::timestamp_batch snapshot() const noexcept override { return batch_; }
    void begin(MTL::Device& adapter, const gpu::timestamp_record_request& request,
               std::shared_ptr<timestamp_submission> submission);
    void write(MTL::CommandBuffer& commands);
    void end(MTL::CommandBuffer& commands);
    void arm() noexcept { batch_.tail_armed = true; }
    uint64_t submitted_at() const noexcept { return submission_ ? submission_->load() : 0; }
    gpu::timestamp_read cached() const noexcept;
    gpu::timestamp_read read(const timestamp_read_context& context);
    void count_memory(const std::shared_ptr<gpu::memory_ledger>& ledger);

  private:
    friend struct timestamp_pool_test_access;
    NS::SharedPtr<MTL::CounterSampleBuffer> samples_;
    NS::SharedPtr<MTL::Buffer> result_, source_, destination_;
    std::array<gpu::memory_lease, 3> memory_;
    NS::SharedPtr<MTL::SharedEvent> event_;
    std::vector<NS::SharedPtr<MTL::BlitPassDescriptor>> boundaries_;
    std::shared_ptr<timestamp_submission> submission_;
    gpu::timestamp_batch batch_;
    std::vector<uint64_t> ticks_;
    MTL::Timestamp cpu_start_{}, gpu_start_{};
    uint64_t boundary_{};
    uint64_t period_bits_{};
};

struct timestamp_tail {
    std::shared_ptr<timestamp_pool> pool;
    khaoz_gpu_handle token;
};

struct timestamp_recording {
    std::shared_ptr<timestamp_submission> submission = std::make_shared<timestamp_submission>();
    std::vector<std::shared_ptr<timestamp_pool>> pools;
    std::optional<timestamp_tail> tail;
};

} // namespace khaoz::metal
