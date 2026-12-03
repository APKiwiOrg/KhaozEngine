#include <doctest/doctest.h>

#include "gpu/backend_device.hpp"
#include "gpu/device_open.hpp"
#include "gpu/dispatch.hpp"
#include "gpu/validation_delivery.hpp"
#include "gpu_mutex_observation.hpp"

#include <array>
#include <bit>
#include <functional>
#include <future>
#include <memory>
#include <thread>
#include <vulkan/vulkan.h>

namespace khaoz::gpu {

class registry_test_access {
  public:
    static bool completes_with_gate_held(handles& owner, auto poll) {
        auto& mutex = owner.mutex_;
        std::jthread poller;
        std::unique_lock gate(mutex);
        poller = std::jthread([&] {
            mutex_test_access::wait_until_armed(mutex);
            poll();
            mutex_test_access::complete(mutex);
        });
        mutex_test_access::arm(mutex);
        const bool completed = mutex_test_access::outcome(mutex) == mutex_test_access::event::complete;
        gate.unlock();
        poller.join();
        mutex_test_access::disarm(mutex);
        return completed;
    }
};

} // namespace khaoz::gpu

namespace {
using namespace khaoz::gpu;

template <class T> T record() {
    T value{};
    value.size = static_cast<uint32_t>(sizeof(T));
    value.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    return value;
}

class query_pool final : public timestamp_pool {
  public:
    explicit query_pool(uint32_t count) : timestamp_pool(count) {}
    timestamp_batch snapshot() const noexcept override { return batch; }
    timestamp_batch batch{};
};

class query_backend : public backend_device {
  public:
    explicit query_backend(backend_kind kind = backend_kind::metal) : kind_(kind) {}

    backend_kind backend() const noexcept override { return kind_; }
    void require_call(khaoz_gpu_handle) override {}
    khaoz_gpu_handle create_timestamp_pool(timestamp_pool_request request) override {
        pool = std::make_shared<query_pool>(request.capacity);
        return registry().add<timestamp_pool>(request.owner, KHAOZ_GPU_KIND_TIMESTAMP_POOL, pool);
    }
    timestamp_recording_info inspect_timestamp_recording(timestamp_recording_target) override {
        return {recording, false};
    }
    void record_timestamps(const timestamp_record_request& request) override { marker = request; }
    timestamp_read try_resolve_timestamps(const timestamp_poll_request& request) override {
        resolved_fence = request.fence;
        if (lose_in_poll)
            registry().set_device_fault(request.owner,
                                        {std::bit_cast<uint32_t>(static_cast<int32_t>(VK_ERROR_DEVICE_LOST)), true});
        if (on_poll)
            on_poll();
        return result;
    }
    bool acquire_timestamp_call() noexcept override {
        ++timestamp_calls;
        return true;
    }
    void release_timestamp_call() noexcept override {
        --timestamp_calls;
        timestamp_calls.notify_all();
    }
    diagnostic_read read_pipeline_diagnostics(const diagnostic_request& request) override {
        read_kind = request.kind;
        return diagnostics;
    }

    bool lose_in_poll{};
    std::atomic_uint32_t timestamp_calls{};
    std::function<void()> on_poll;
    uint64_t recording{11};
    std::shared_ptr<query_pool> pool;
    timestamp_record_request marker{};
    timestamp_read result{KHAOZ_GPU_TIMESTAMP_PENDING};
    khaoz_gpu_handle resolved_fence{};
    diagnostic_read diagnostics{KHAOZ_GPU_DIAGNOSTIC_AVAILABLE, KHAOZ_GPU_DIAGNOSTIC_NONE, {'{', '}'}};
    khaoz_gpu_diagnostic_read_kind read_kind{KHAOZ_GPU_DIAGNOSTIC_CONSTRUCTION_IDENTITY};

  private:
    const backend_kind kind_;
};

struct query_fixture {
    ~query_fixture() {
        call(nullptr, [&] { registry().detach_device(owner); });
    }

    khaoz_status create() { return khaoz_gpu_timestamp_pool_create(owner, &pool_desc, &created, &refusal); }
    khaoz_status timestamp() { return khaoz_gpu_commands_timestamps(owner, list, &command, &refusal); }
    khaoz_status poll() {
        return khaoz_gpu_timestamp_try_resolve(owner, pool, &resolve_desc, &resolve_result, &refusal);
    }
    khaoz_status read() {
        return khaoz_gpu_pipeline_read_diagnostics(owner, pipeline, &read_desc, &read_result, &refusal);
    }
    void ended(uint32_t count) { registry().set_timestamp_batch_state(pool, count, true); }

    std::shared_ptr<query_backend> backend{std::make_shared<query_backend>()};
    khaoz_gpu_handle owner{registry().add_device(backend)};
    khaoz_gpu_handle list{registry().add(owner, KHAOZ_GPU_KIND_COMMANDS, std::make_shared<int>())};
    khaoz_gpu_handle fence{registry().add(owner, KHAOZ_GPU_KIND_FENCE, std::make_shared<int>())};
    khaoz_gpu_handle pipeline{registry().add(owner, KHAOZ_GPU_KIND_COMPUTE_PIPELINE, std::make_shared<int>())};
    khaoz_gpu_handle pool{backend->create_timestamp_pool({owner, 3})};
    khaoz_gpu_handle created{};
    khaoz_gpu_refusal refusal{};
    std::array<uint64_t, 3> ticks{99, 99, 99};
    std::array<uint8_t, 3> bytes{0xff, 0xff, 0xff};
    khaoz_gpu_timestamp_pool_desc pool_desc{sizeof(pool_desc), KHAOZ_GPU_DESCRIPTOR_VERSION, 3};
    khaoz_gpu_timestamp_command_desc command{sizeof(command), KHAOZ_GPU_DESCRIPTOR_VERSION, pool,
                                             abi_u32(KHAOZ_GPU_TIMESTAMP_BEGIN), 2};
    khaoz_gpu_timestamp_resolve_desc resolve_desc{sizeof(resolve_desc), KHAOZ_GPU_DESCRIPTOR_VERSION, fence,
                                                  ticks.data(), 3};
    khaoz_gpu_timestamp_resolve_result resolve_result{record<khaoz_gpu_timestamp_resolve_result>()};
    khaoz_gpu_diagnostic_read_desc read_desc{sizeof(read_desc),
                                             KHAOZ_GPU_DESCRIPTOR_VERSION,
                                             abi_u32(KHAOZ_GPU_DIAGNOSTIC_PIPELINE_METADATA),
                                             3,
                                             bytes.data(),
                                             1,
                                             2,
                                             2,
                                             64,
                                             64,
                                             2};
    khaoz_gpu_diagnostic_read_result read_result{record<khaoz_gpu_diagnostic_read_result>()};
};
khaoz_status poll_before_registry_gate_release(query_fixture& live) {
    khaoz_status status{};
    const bool completed = registry_test_access::completes_with_gate_held(registry(), [&] { status = live.poll(); });
    REQUIRE_MESSAGE(completed, "The timestamp poll attempted a blocking registry acquisition");
    return status;
}

} // namespace

TEST_SUITE("GpuQueryContract") {
    TEST_CASE("TimestampPoolIsCreatedUnderItsDevice") {
        query_fixture live;
        REQUIRE(live.create() == KHAOZ_OK);
        const auto pool = registry().get<timestamp_pool>(live.owner, live.created, KHAOZ_GPU_KIND_TIMESTAMP_POOL);
        CHECK(pool->capacity == live.pool_desc.capacity);
    }

    TEST_CASE("TimestampPoolRejectsZeroCapacity") {
        query_fixture live;
        live.pool_desc.capacity = 0;
        CHECK(live.create() == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_RANGE));
    }

    TEST_CASE("TimestampMarkersRouteToTheOwningRecording") {
        query_fixture live;
        REQUIRE(live.timestamp() == KHAOZ_OK);
        CHECK(live.backend->marker.operation == KHAOZ_GPU_TIMESTAMP_BEGIN);
        CHECK(live.backend->marker.target.commands == live.list);
        CHECK(live.backend->marker.pool_token == live.pool);
        const auto pool = live.backend->marker.pool;
        REQUIRE(pool.get() != nullptr);
        CHECK(pool->capacity == live.pool_desc.capacity);
        CHECK(live.backend->marker.recording_id == live.backend->recording);

        live.backend->pool->batch = {live.list, live.backend->recording, 2, 1, timestamp_phase::recording};
        live.command.operation = KHAOZ_GPU_TIMESTAMP_WRITE;
        live.command.value = 1;
        REQUIRE(live.timestamp() == KHAOZ_OK);
        CHECK(live.backend->marker.operation == KHAOZ_GPU_TIMESTAMP_WRITE);
        CHECK(live.backend->marker.value == 1);

        live.command.operation = KHAOZ_GPU_TIMESTAMP_ARM_FINAL;
        REQUIRE(live.timestamp() == KHAOZ_OK);
        CHECK(live.backend->marker.operation == KHAOZ_GPU_TIMESTAMP_ARM_FINAL);
        CHECK(live.backend->marker.value == 1);

        live.backend->pool->batch.next = 2;
        live.command.operation = KHAOZ_GPU_TIMESTAMP_END;
        live.command.value = 0;
        REQUIRE(live.timestamp() == KHAOZ_OK);
        CHECK(live.backend->marker.operation == KHAOZ_GPU_TIMESTAMP_END);
    }

    TEST_CASE("TimestampRefusalIdentifiesTheRecording") {
        query_fixture live;
        live.command.operation = KHAOZ_GPU_TIMESTAMP_WRITE;
        live.command.value = 0;
        live.backend->pool->batch = {live.list, live.backend->recording + 1, 2, 0, timestamp_phase::recording};
        CHECK(live.timestamp() == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_TIMESTAMP_WRONG_RECORDING));
        CHECK(live.refusal.subject == live.pool);
        CHECK(live.refusal.limit == live.backend->recording);
    }

    TEST_CASE("TimestampFinalIndexRefusalIdentifiesTheLastIndex") {
        query_fixture live;
        live.command.operation = KHAOZ_GPU_TIMESTAMP_ARM_FINAL;
        live.command.value = 0;
        live.backend->pool->batch = {live.list, live.backend->recording, 2, 1, timestamp_phase::recording};
        CHECK(live.timestamp() == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_TIMESTAMP_FINAL_INDEX));
        CHECK(live.refusal.invalid_value == 0);
        CHECK(live.refusal.binding == 1);
        CHECK(live.refusal.required_usage == 2);
    }

    TEST_CASE("TimestampCommandRejectsForeignPool") {
        query_fixture live;
        query_fixture foreign;
        live.command.pool = foreign.pool;
        CHECK(live.timestamp() == KHAOZ_ERROR_WRONG_OWNER);
        CHECK(live.refusal.subject == foreign.pool);
        CHECK(live.refusal.expected_owner == live.owner);
        CHECK(live.refusal.actual_owner == foreign.owner);
    }

    TEST_CASE("TimestampPollDoesNotWaitForTheRegistryGate") {
        query_fixture live;
        live.ended(2);
        CHECK(poll_before_registry_gate_release(live) == KHAOZ_OK);
        CHECK(live.resolve_result.status == abi_u32(KHAOZ_GPU_TIMESTAMP_PENDING));
        CHECK(live.resolve_result.period_bits == 0);
        CHECK(live.ticks == std::array<uint64_t, 3>{99, 99, 99});
    }

    TEST_CASE("LegacyFencePollRoutesWithoutWaitingForTheRegistryGate") {
        query_fixture live;
        SUBCASE("healthy") {}
        SUBCASE("device loss published") {
            registry().set_device_fault(live.owner,
                                        {std::bit_cast<uint32_t>(static_cast<int32_t>(VK_ERROR_DEVICE_LOST)), true});
        }
        khaoz_status status{};
        uint32_t signaled{1};
        const auto poll = [&] { status = khaoz_gpu_fence_signaled(live.owner, live.fence, &signaled, &live.refusal); };
        REQUIRE(registry_test_access::completes_with_gate_held(registry(), poll));
        CHECK(status == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_UNSUPPORTED));
        CHECK(live.refusal.subject == live.owner);
        CHECK(signaled == 0);
    }

    TEST_CASE("LegacyFencePollRefusesARecycledVulkanToken") {
        const auto retired = registry().add_device(std::make_shared<query_backend>(backend_kind::vulkan));
        registry().detach_device(retired);
        query_fixture replacement;

        uint32_t signaled{1};
        CHECK(khaoz_gpu_fence_signaled(retired, replacement.fence, &signaled, &replacement.refusal) ==
              KHAOZ_ERROR_STALE_HANDLE);
        CHECK(replacement.refusal.reason == abi_u32(KHAOZ_GPU_REASON_STALE));
        CHECK(replacement.refusal.subject == retired);
        CHECK(signaled == 0);

        CHECK(khaoz_gpu_fence_signaled(replacement.owner, replacement.fence, &signaled, &replacement.refusal) ==
              KHAOZ_ERROR_UNSUPPORTED);
        CHECK(replacement.refusal.reason == abi_u32(KHAOZ_GPU_REASON_UNSUPPORTED));
        CHECK(replacement.refusal.subject == replacement.owner);
    }

    TEST_CASE("TimestampPollRefusesPublishedDeviceLoss") {
        query_fixture live;
        live.ended(2);
        registry().set_device_fault(live.owner,
                                    {std::bit_cast<uint32_t>(static_cast<int32_t>(VK_ERROR_DEVICE_LOST)), true});
        CHECK(poll_before_registry_gate_release(live) == KHAOZ_ERROR_FAULTED);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_DEVICE_LOST));
        CHECK(live.ticks == std::array<uint64_t, 3>{99, 99, 99});
    }

    TEST_CASE("TimestampPollRefusesLossDiscoveredByTheBackend") {
        query_fixture live;
        constexpr std::array<uint64_t, 2> elapsed{0, 7};
        live.ended(2);
        live.backend->lose_in_poll = true;
        live.backend->result = {KHAOZ_GPU_TIMESTAMP_READY, elapsed, std::bit_cast<uint64_t>(2.5)};
        live.resolve_result.period_bits = 17;
        CHECK(live.poll() == KHAOZ_ERROR_FAULTED);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_DEVICE_LOST));
        CHECK(live.resolve_result.period_bits == 17);
        CHECK(live.ticks == std::array<uint64_t, 3>{99, 99, 99});
    }

    TEST_CASE("TimestampPollKeepsDeviceLossAheadOfAnotherPublishedFault") {
        query_fixture live;
        live.ended(2);
        const auto encode = [](VkResult result) { return std::bit_cast<uint32_t>(static_cast<int32_t>(result)); };
        registry().set_device_fault(live.owner, {encode(VK_ERROR_INITIALIZATION_FAILED), false});
        CHECK(live.poll() == KHAOZ_ERROR_FAULTED);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_DEVICE_STATE));
        registry().set_device_fault(live.owner, {encode(VK_ERROR_DEVICE_LOST), true});
        registry().set_device_fault(live.owner, {encode(VK_ERROR_OUT_OF_HOST_MEMORY), false});
        CHECK(live.poll() == KHAOZ_ERROR_FAULTED);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_DEVICE_LOST));
        CHECK(live.ticks == std::array<uint64_t, 3>{99, 99, 99});
    }

    TEST_CASE("TimestampPollPrioritizesValidationReentry") {
        query_fixture live;
        live.ended(2);
        live.resolve_desc.fence = 0;
        const validation_delivery sink{live.owner};
        CHECK(live.poll() == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_VALIDATION_REENTRY));
        CHECK(live.refusal.subject == live.owner);
    }

    TEST_CASE("DiagnosticReadPrioritizesValidationReentry") {
        query_fixture live;
        ++live.read_desc.version;
        const validation_delivery sink{live.owner};
        CHECK(live.read() == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_VALIDATION_REENTRY));
        CHECK(live.refusal.subject == live.owner);
    }

    TEST_CASE("TimestampPollRejectsTooSmallOutput") {
        query_fixture live;
        live.ended(2);
        live.resolve_desc.tick_capacity = 1;
        live.resolve_result.period_bits = 7;
        CHECK(live.poll() == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_TIMESTAMP_OUTPUT));
        CHECK(live.refusal.invalid_value == 1);
        CHECK(live.refusal.limit == 2);
        CHECK(live.resolve_result.period_bits == 7);
    }

    TEST_CASE("TimestampPollKeepsTheDeviceThroughPublicationAndChildRelease") {
        query_fixture live;
        struct release_observation {
            const query_fixture& fixture;
            std::atomic_bool device_released{};
            bool released_with_device{};
            bool published_before_release{};
        } observed{live};
        struct observed_pool final : timestamp_pool {
            explicit observed_pool(release_observation& result) : timestamp_pool(2), outcome(result) {}
            ~observed_pool() override {
                outcome.released_with_device =
                    outcome.fixture.backend->timestamp_calls.load() == 1 && !outcome.device_released.load();
                outcome.published_before_release =
                    outcome.fixture.resolve_result.status == abi_u32(KHAOZ_GPU_TIMESTAMP_READY);
            }
            timestamp_batch snapshot() const noexcept override { return {}; }
            release_observation& outcome;
        };
        live.pool = registry().add<timestamp_pool>(live.owner, KHAOZ_GPU_KIND_TIMESTAMP_POOL,
                                                   std::make_shared<observed_pool>(observed));
        live.ended(2);
        constexpr std::array<uint64_t, 2> ticks{0, 9};
        live.backend->result = {KHAOZ_GPU_TIMESTAMP_READY, ticks, std::bit_cast<uint64_t>(1.0)};
        std::promise<void> entered;
        std::promise<void> resume;
        auto read_entered = entered.get_future();
        auto read_resume = resume.get_future();
        live.backend->on_poll = [&] {
            entered.set_value();
            read_resume.wait();
        };
        auto poll = std::async(std::launch::async, [&] { return live.poll(); });
        read_entered.wait();
        const auto while_parked = live.backend->timestamp_calls.load();
        registry().remove(live.owner, live.pool).reset();
        std::promise<void> closing;
        auto closing_observed = closing.get_future();
        auto teardown = std::async(std::launch::async, [&] {
            auto active = live.backend->timestamp_calls.load();
            if (active == 0)
                observed.device_released = true;
            closing.set_value();
            while (active != 0) {
                live.backend->timestamp_calls.wait(active);
                active = live.backend->timestamp_calls.load();
            }
            observed.device_released = true;
        });
        closing_observed.wait();
        resume.set_value();
        CHECK(poll.get() == KHAOZ_OK);
        teardown.get();
        CHECK(observed.device_released.load());
        CHECK(while_parked == 1);
        CHECK(observed.released_with_device);
        CHECK(observed.published_before_release);
        CHECK(live.backend->timestamp_calls.load() == 0);
    }

    TEST_CASE("TimestampPollKeepsOutputUntilReady") {
        query_fixture live;
        constexpr std::array<uint64_t, 2> elapsed{0, 7};
        live.ended(2);
        REQUIRE(live.poll() == KHAOZ_OK);
        CHECK(live.resolve_result.status == abi_u32(KHAOZ_GPU_TIMESTAMP_PENDING));
        CHECK(live.resolve_result.period_bits == 0);
        CHECK(live.ticks == std::array<uint64_t, 3>{99, 99, 99});
        live.backend->result = {KHAOZ_GPU_TIMESTAMP_READY, elapsed, std::bit_cast<uint64_t>(2.5)};
        REQUIRE(live.poll() == KHAOZ_OK);
        CHECK(live.backend->resolved_fence == live.fence);
        CHECK(live.resolve_result.status == abi_u32(KHAOZ_GPU_TIMESTAMP_READY));
        CHECK(live.resolve_result.written_ticks == elapsed.size());
        CHECK(live.resolve_result.period_bits == std::bit_cast<uint64_t>(2.5));
        CHECK(live.ticks == std::array<uint64_t, 3>{0, 7, 99});
        live.ticks = {99, 99, 99};
        REQUIRE(live.poll() == KHAOZ_OK);
        CHECK(live.resolve_result.status == abi_u32(KHAOZ_GPU_TIMESTAMP_READY));
        CHECK(live.resolve_result.period_bits == std::bit_cast<uint64_t>(2.5));
        CHECK(live.ticks == std::array<uint64_t, 3>{0, 7, 99});
    }

    TEST_CASE("TimestampPollRejectsInvalidCalibrationWithoutPublishing") {
        query_fixture live;
        constexpr std::array<uint64_t, 2> elapsed{0, 7};
        live.ended(2);
        live.backend->result = {KHAOZ_GPU_TIMESTAMP_READY, elapsed, std::bit_cast<uint64_t>(-2.5)};
        REQUIRE(live.poll() == KHAOZ_OK);
        CHECK(live.resolve_result.status == abi_u32(KHAOZ_GPU_TIMESTAMP_INVALID));
        CHECK(live.resolve_result.written_ticks == 0);
        CHECK(live.resolve_result.period_bits == 0);
        CHECK(live.ticks == std::array<uint64_t, 3>{99, 99, 99});
        live.ticks = {88, 88, 88};
        REQUIRE(live.poll() == KHAOZ_OK);
        CHECK(live.resolve_result.status == abi_u32(KHAOZ_GPU_TIMESTAMP_INVALID));
        CHECK(live.resolve_result.period_bits == 0);
        CHECK(live.ticks == std::array<uint64_t, 3>{88, 88, 88});
    }

    TEST_CASE("DiagnosticReadRejectsUnboundedEnumeration") {
        query_fixture live;
        live.read_desc.max_enumeration_attempts = UINT32_MAX;
        live.read_result.required_bytes = 17;
        CHECK(live.read() == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_DIAGNOSTIC_BUDGET));
        CHECK(live.refusal.binding == abi_u32(KHAOZ_GPU_DIAGNOSTIC_BUDGET_ENUMERATION_ATTEMPTS));
        CHECK(live.refusal.subject == live.pipeline);
        CHECK(live.read_result.required_bytes == 17);
        CHECK(live.bytes == std::array<uint8_t, 3>{0xff, 0xff, 0xff});
    }

    TEST_CASE("DiagnosticReadRejectsInconsistentStatisticLimits") {
        query_fixture live;
        live.read_desc.max_total_statistics =
            live.read_desc.max_executables * live.read_desc.max_statistics_per_executable + 1;
        CHECK(live.read() == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_DIAGNOSTIC_BUDGET));
        CHECK(live.refusal.binding == abi_u32(KHAOZ_GPU_DIAGNOSTIC_BUDGET_TOTAL_STATISTICS));
        CHECK(live.refusal.subject == live.pipeline);
        CHECK(live.read_result.written_bytes == 0);
    }

    TEST_CASE("DiagnosticReadAllowsAZeroByteRefusalProbe") {
        query_fixture live;
        live.read_desc.byte_capacity = 0;
        live.read_desc.bytes = nullptr;
        live.backend->diagnostics = {KHAOZ_GPU_DIAGNOSTIC_UNSUPPORTED, KHAOZ_GPU_DIAGNOSTIC_NOT_REQUESTED};
        REQUIRE(live.read() == KHAOZ_OK);
        CHECK(live.read_result.status == abi_u32(KHAOZ_GPU_DIAGNOSTIC_UNSUPPORTED));
        CHECK(live.read_result.reason == abi_u32(KHAOZ_GPU_DIAGNOSTIC_NOT_REQUESTED));
        CHECK(live.read_result.written_bytes == 0);
    }

    TEST_CASE("DiagnosticReadRoutesBothKindsAndPreservesTheTail") {
        query_fixture live;
        for (auto kind : {KHAOZ_GPU_DIAGNOSTIC_PIPELINE_METADATA, KHAOZ_GPU_DIAGNOSTIC_CONSTRUCTION_IDENTITY}) {
            live.read_desc.kind = abi_u32(kind);
            REQUIRE(live.read() == KHAOZ_OK);
            CHECK(live.backend->read_kind == kind);
            CHECK(live.read_result.status == abi_u32(KHAOZ_GPU_DIAGNOSTIC_AVAILABLE));
            CHECK(live.read_result.reason == abi_u32(KHAOZ_GPU_DIAGNOSTIC_NONE));
            CHECK(live.read_result.written_bytes == 2);
            CHECK(live.bytes == std::array<uint8_t, 3>{'{', '}', 0xff});
        }
    }

    TEST_CASE("DiagnosticReadReportsInsufficientCapacityWithoutPublishing") {
        query_fixture live;
        live.read_desc.byte_capacity = 1;
        REQUIRE(live.read() == KHAOZ_OK);
        CHECK(live.read_result.status == abi_u32(KHAOZ_GPU_DIAGNOSTIC_INVALID));
        CHECK(live.read_result.reason == abi_u32(KHAOZ_GPU_DIAGNOSTIC_LIMIT_EXCEEDED));
        CHECK(live.read_result.required_bytes == 2);
        CHECK(live.read_result.written_bytes == 0);
        CHECK(live.bytes == std::array<uint8_t, 3>{0xff, 0xff, 0xff});
    }

    TEST_CASE("DiagnosticReadReportsUnavailableWithoutPublishing") {
        query_fixture live;
        live.backend->diagnostics = {KHAOZ_GPU_DIAGNOSTIC_UNSUPPORTED, KHAOZ_GPU_DIAGNOSTIC_NOT_REQUESTED};
        REQUIRE(live.read() == KHAOZ_OK);
        CHECK(live.read_result.status == abi_u32(KHAOZ_GPU_DIAGNOSTIC_UNSUPPORTED));
        CHECK(live.read_result.reason == abi_u32(KHAOZ_GPU_DIAGNOSTIC_NOT_REQUESTED));
        CHECK(live.read_result.written_bytes == 0);
        CHECK(live.bytes == std::array<uint8_t, 3>{0xff, 0xff, 0xff});
    }

    TEST_CASE("DiagnosticCreationValidatesModeBeforeBackendDispatch") {
        auto desc = record<khaoz_gpu_device_diagnostic_desc>();
        desc.legacy = record<khaoz_gpu_device_desc>();
        desc.legacy.validation = abi_u32(KHAOZ_GPU_VALIDATION_PROBE) + 1;
        desc.backend = KHAOZ_GPU_BACKEND_METAL;
        khaoz_gpu_handle device{123};
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_device_create_v2(&desc, &device, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_INVALID_ARGUMENT));
        CHECK(device == 0);
    }

    TEST_CASE("DiagnosticCreationValidatesFrameDepthBeforeBackendDispatch") {
        auto desc = record<khaoz_gpu_device_diagnostic_desc>();
        desc.legacy = record<khaoz_gpu_device_desc>();
        desc.backend = KHAOZ_GPU_BACKEND_METAL;
        SUBCASE("below minimum") { desc.frames_in_flight = 1; }
        SUBCASE("above maximum") { desc.frames_in_flight = 17; }
        khaoz_gpu_handle device{123};
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_device_create_v2(&desc, &device, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_INVALID_ARGUMENT));
        CHECK(device == 0);
    }

    TEST_CASE("DiagnosticCreationIdentifiesAnUnavailableBackend") {
        auto desc = record<khaoz_gpu_device_diagnostic_desc>();
        desc.legacy = record<khaoz_gpu_device_desc>();
        desc.backend = KHAOZ_GPU_BACKEND_METAL;
        khaoz_gpu_handle device{123};
        khaoz_gpu_refusal refusal{};
#if defined(__APPLE__)
        CHECK(create_device_v2(&desc, &device, &refusal, unavailable_metal_device) == KHAOZ_ERROR_UNSUPPORTED);
#else
        CHECK(khaoz_gpu_device_create_v2(&desc, &device, &refusal) == KHAOZ_ERROR_UNSUPPORTED);
#endif
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_BACKEND_UNAVAILABLE));
        CHECK(refusal.invalid_value == abi_u32(KHAOZ_GPU_BACKEND_METAL));
        CHECK(device == 0);
    }

    TEST_CASE("DiagnosticCreationRefusesFrozenRuntimeInvocations") {
        auto desc = record<khaoz_gpu_device_diagnostic_desc>();
        desc.legacy = record<khaoz_gpu_device_desc>();
        desc.diagnostic_features = abi_u32(KHAOZ_GPU_DIAGNOSTIC_RUNTIME_INVOCATIONS);
        khaoz_gpu_handle device{123};
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_device_create_v2(&desc, &device, &refusal) == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_DIAGNOSTICS_UNAVAILABLE));
        CHECK(refusal.invalid_value == desc.diagnostic_features);
        CHECK(refusal.binding == abi_u32(KHAOZ_GPU_DIAGNOSTIC_BACKEND_UNAVAILABLE));
        CHECK(device == 0);
    }

    TEST_CASE("DiagnosticCreationValidatesNestedHeader") {
        auto desc = record<khaoz_gpu_device_diagnostic_desc>();
        desc.legacy = record<khaoz_gpu_device_desc>();
        ++desc.legacy.version;
        desc.diagnostic_features = KHAOZ_GPU_DIAGNOSTIC_COMPILER_METADATA;
        khaoz_gpu_handle device{};
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_device_create_v2(&desc, &device, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_DESCRIPTOR));
    }

    TEST_CASE("TimestampCreateChecksSize") {
        query_fixture live;
        live.created = 123;
        --live.pool_desc.size;
        live.pool_desc.capacity = 0;
        CHECK(live.create() == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_DESCRIPTOR));
        CHECK(live.created == 123);
    }

    TEST_CASE("TimestampCreateChecksVersion") {
        query_fixture live;
        live.created = 123;
        ++live.pool_desc.version;
        CHECK(live.create() == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_DESCRIPTOR));
        CHECK(live.created == 123);
    }

    TEST_CASE("TimestampCommandChecksSize") {
        query_fixture live;
        --live.command.size;
        live.command.operation = 99;
        CHECK(live.timestamp() == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_DESCRIPTOR));
        CHECK(live.backend->marker.pool_token == 0);
    }

    TEST_CASE("TimestampCommandChecksVersion") {
        query_fixture live;
        ++live.command.version;
        CHECK(live.timestamp() == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_DESCRIPTOR));
        CHECK(live.backend->marker.pool_token == 0);
    }

    TEST_CASE("TimestampPollChecksSize") {
        query_fixture live;
        live.ended(2);
        live.resolve_result.period_bits = 123;
        --live.resolve_desc.size;
        live.resolve_desc.tick_capacity = 0;
        CHECK(live.poll() == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_DESCRIPTOR));
        CHECK(live.resolve_result.period_bits == 123);
    }

    TEST_CASE("TimestampPollChecksVersion") {
        query_fixture live;
        live.ended(2);
        live.resolve_result.period_bits = 123;
        ++live.resolve_desc.version;
        CHECK(live.poll() == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_DESCRIPTOR));
        CHECK(live.resolve_result.period_bits == 123);
    }

    TEST_CASE("TimestampPollOutputChecksSize") {
        query_fixture live;
        live.ended(2);
        live.resolve_result.period_bits = 123;
        --live.resolve_result.size;
        live.resolve_result.status = 99;
        CHECK(live.poll() == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_DESCRIPTOR));
        CHECK(live.resolve_result.period_bits == 123);
    }

    TEST_CASE("TimestampPollOutputChecksVersion") {
        query_fixture live;
        live.ended(2);
        live.resolve_result.period_bits = 123;
        ++live.resolve_result.version;
        CHECK(live.poll() == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_DESCRIPTOR));
        CHECK(live.resolve_result.period_bits == 123);
    }

    TEST_CASE("DiagnosticReadChecksSize") {
        query_fixture live;
        live.read_result.required_bytes = 123;
        --live.read_desc.size;
        live.read_desc.kind = 99;
        CHECK(live.read() == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_DESCRIPTOR));
        CHECK(live.read_result.required_bytes == 123);
    }

    TEST_CASE("DiagnosticReadChecksVersion") {
        query_fixture live;
        live.read_result.required_bytes = 123;
        ++live.read_desc.version;
        CHECK(live.read() == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_DESCRIPTOR));
        CHECK(live.read_result.required_bytes == 123);
    }

    TEST_CASE("DiagnosticReadOutputChecksSize") {
        query_fixture live;
        live.read_result.required_bytes = 123;
        --live.read_result.size;
        live.read_result.status = 99;
        CHECK(live.read() == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_DESCRIPTOR));
        CHECK(live.read_result.required_bytes == 123);
    }

    TEST_CASE("DiagnosticReadOutputChecksVersion") {
        query_fixture live;
        live.read_result.required_bytes = 123;
        ++live.read_result.version;
        CHECK(live.read() == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_DESCRIPTOR));
        CHECK(live.read_result.required_bytes == 123);
    }

    TEST_CASE("DiagnosticCreationChecksSize") {
        auto desc = record<khaoz_gpu_device_diagnostic_desc>();
        desc.legacy = record<khaoz_gpu_device_desc>();
        --desc.size;
        desc.diagnostic_features = KHAOZ_GPU_DIAGNOSTIC_COMPILER_METADATA;
        khaoz_gpu_handle device{};
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_device_create_v2(&desc, &device, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_DESCRIPTOR));
    }

    TEST_CASE("DiagnosticCreationChecksVersion") {
        auto desc = record<khaoz_gpu_device_diagnostic_desc>();
        desc.legacy = record<khaoz_gpu_device_desc>();
        ++desc.version;
        desc.diagnostic_features = KHAOZ_GPU_DIAGNOSTIC_COMPILER_METADATA;
        khaoz_gpu_handle device{};
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_device_create_v2(&desc, &device, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_DESCRIPTOR));
    }

    TEST_CASE("TimestampCreateRejectsStaleToken") {
        query_fixture live;
        const auto previous = live.owner;
        live.owner = 0;
        CHECK(live.create() == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(live.refusal.subject == live.owner);
        CHECK(live.refusal.expected_kind == abi_u32(KHAOZ_GPU_KIND_DEVICE));
        live.owner = previous;
    }

    TEST_CASE("TimestampCreateRejectsWrongKind") {
        query_fixture live;
        const auto previous = live.owner;
        live.owner = live.list;
        CHECK(live.create() == KHAOZ_ERROR_WRONG_KIND);
        CHECK(live.refusal.subject == live.owner);
        CHECK(live.refusal.expected_kind == abi_u32(KHAOZ_GPU_KIND_DEVICE));
        live.owner = previous;
    }

    TEST_CASE("TimestampCommandRejectsStaleToken") {
        query_fixture live;
        const auto previous = live.command.pool;
        live.command.pool = 0;
        CHECK(live.timestamp() == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(live.refusal.subject == live.command.pool);
        CHECK(live.refusal.expected_kind == abi_u32(KHAOZ_GPU_KIND_TIMESTAMP_POOL));
        live.command.pool = previous;
    }

    TEST_CASE("TimestampCommandRejectsWrongKind") {
        query_fixture live;
        const auto previous = live.command.pool;
        live.command.pool = live.pipeline;
        CHECK(live.timestamp() == KHAOZ_ERROR_WRONG_KIND);
        CHECK(live.refusal.subject == live.command.pool);
        CHECK(live.refusal.expected_kind == abi_u32(KHAOZ_GPU_KIND_TIMESTAMP_POOL));
        live.command.pool = previous;
    }

    TEST_CASE("TimestampPollRejectsStaleToken") {
        query_fixture live;
        live.ended(2);
        registry().remove(live.owner, live.fence);
        const auto replacement = registry().add(live.owner, KHAOZ_GPU_KIND_FENCE, std::make_shared<int>());
        REQUIRE(replacement != live.fence);
        CHECK(live.poll() == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(live.refusal.subject == live.fence);
        CHECK(live.refusal.expected_kind == abi_u32(KHAOZ_GPU_KIND_FENCE));
    }

    TEST_CASE("TimestampPollRejectsWrongKind") {
        query_fixture live;
        live.ended(2);
        const auto previous = live.resolve_desc.fence;
        live.resolve_desc.fence = live.list;
        CHECK(live.poll() == KHAOZ_ERROR_WRONG_KIND);
        CHECK(live.refusal.subject == live.resolve_desc.fence);
        CHECK(live.refusal.expected_kind == abi_u32(KHAOZ_GPU_KIND_FENCE));
        live.resolve_desc.fence = previous;
    }

    TEST_CASE("DiagnosticReadRejectsStaleToken") {
        query_fixture live;
        const auto previous = live.pipeline;
        live.pipeline = 0;
        CHECK(live.read() == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(live.refusal.subject == live.pipeline);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_STALE));
        live.pipeline = previous;
    }

    TEST_CASE("DiagnosticReadRejectsWrongKind") {
        query_fixture live;
        const auto previous = live.pipeline;
        live.pipeline = live.list;
        CHECK(live.read() == KHAOZ_ERROR_WRONG_KIND);
        CHECK(live.refusal.subject == live.pipeline);
        CHECK(live.refusal.expected_kind == abi_u32(KHAOZ_GPU_KIND_GRAPHICS_PIPELINE));
        live.pipeline = previous;
    }
}
