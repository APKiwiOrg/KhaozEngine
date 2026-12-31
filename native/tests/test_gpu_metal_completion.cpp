#include "doctest_skip.hpp"
#include "gpu/metal/api.hpp"
#include "gpu/recording_lifetime.hpp"
#include "gpu_metal_checkpoint_gate.hpp"
#include "gpu_metal_event_gate.hpp"
#include "gpu_metal_fixture.hpp"
#include "gpu_registry_test_access.hpp"
#include "gpu_test_device.hpp"

#include <array>
#include <atomic>
#include <bit>
#include <chrono>
#include <future>
#include <ostream>

using namespace khaoz::gpu;
using namespace khaoz::gpu::test;
using namespace khaoz::metal;

namespace khaoz::metal {
struct timestamp_pool_test_access {
    static uint64_t exchange_first_counter(timestamp_pool& pool, uint64_t value) noexcept {
        return std::exchange(*static_cast<uint64_t*>(pool.result_->contents()), value);
    }
};
} // namespace khaoz::metal

namespace {

class metal_completion_fixture {
  public:
    explicit metal_completion_fixture(uint32_t depth = 0) {
        khaoz_gpu_device_diagnostic_desc request{};
        request.size = sizeof(request);
        request.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        request.legacy.size = sizeof(request.legacy);
        request.legacy.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        request.backend = abi_u32(KHAOZ_GPU_BACKEND_METAL);
        request.frames_in_flight = depth;
        ok(khaoz_gpu_device_create_v2(&request, &owner, nullptr));
        ok(khaoz_gpu_commands_create(owner, &commands, nullptr));
        ok(khaoz_gpu_fence_create(owner, &fence, nullptr));
    }

    ~metal_completion_fixture() {
        if (owner != 0)
            khaoz_gpu_device_destroy(owner, nullptr);
    }

    metal_completion_fixture(const metal_completion_fixture&) = delete;
    metal_completion_fixture& operator=(const metal_completion_fixture&) = delete;

    void begin() const { ok(khaoz_gpu_commands_begin(owner, commands, nullptr)); }
    void end() const { ok(khaoz_gpu_commands_end(owner, commands, nullptr)); }
    void submit() const { ok(khaoz_gpu_submit(owner, commands, &fence, 1, nullptr)); }

    khaoz_gpu_handle timestamps() const {
        const khaoz_gpu_timestamp_pool_desc desc{sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, 2};
        khaoz_gpu_handle pool{};
        khaoz_gpu_refusal refusal{};
        const auto status = khaoz_gpu_timestamp_pool_create(owner, &desc, &pool, &refusal);
        if (status == KHAOZ_ERROR_UNSUPPORTED) {
            CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_TIMESTAMP_UNAVAILABLE));
            khaoz::test::skip_case("This GPU has no timestamp counters. The case runs on a physical Mac.");
            return 0;
        }
        ok(status);
        return pool;
    }

    void arm_timestamp_tail(khaoz_gpu_handle pool) const {
        khaoz_gpu_timestamp_command_desc marker{sizeof(marker), KHAOZ_GPU_DESCRIPTOR_VERSION, pool, 0, 0};
        const auto mark = [&](khaoz_gpu_timestamp_operation operation, uint32_t value) {
            marker.operation = abi_u32(operation);
            marker.value = value;
            ok(khaoz_gpu_commands_timestamps(owner, commands, &marker, nullptr));
        };
        mark(KHAOZ_GPU_TIMESTAMP_BEGIN, 2);
        mark(KHAOZ_GPU_TIMESTAMP_WRITE, 0);
        mark(KHAOZ_GPU_TIMESTAMP_ARM_FINAL, 1);
    }

    khaoz_gpu_handle owner{};
    khaoz_gpu_handle commands{};
    khaoz_gpu_handle fence{};
};

void release_held_completion(const metal_fixture& fixture, const completion_checkpoint_test_gate& gate) {
    gate.wait_until_entered();
    uint32_t complete{1};
    const auto status = khaoz_gpu_device_wait(fixture.owner, 0, &complete, nullptr);
    gate.release();
    ok(status);
    CHECK(complete == 0);
}

void require_signaled_with_registry_busy(const metal_fixture& fixture, khaoz_gpu_handle fence) {
    khaoz_status status{};
    uint32_t signaled{};
    REQUIRE(registry_test_access::completes_with_gate_held(
        registry(), [&] { status = khaoz_gpu_fence_signaled(fixture.owner, fence, &signaled, nullptr); }));
    ok(status);
    CHECK(signaled == 1);
}

void require_signaled_with_state_busy(const metal_fixture& fixture, const std::shared_ptr<device>& candidate,
                                      khaoz_gpu_handle fence) {
    uint32_t signaled{};
    const std::lock_guard held(candidate->state());
    const auto status = std::async(std::launch::async, [&] {
                            return khaoz_gpu_fence_signaled(fixture.owner, fence, &signaled, nullptr);
                        }).get();
    ok(status);
    CHECK(signaled == 1);
}

} // namespace

TEST_SUITE("GpuMetal") {
    TEST_CASE("MetalIdleReadbackSurvivesRegistryContention") {
        metal_fixture fixture;
        const auto commands = fixture.list();
        const auto fence = fixture.fence();
        const auto staging = fixture.buffer(abi_u32(KHAOZ_GPU_BUFFER_STAGING));
        constexpr uint32_t payload = 0x527c9b20;
        ok(khaoz_gpu_commands_begin(fixture.owner, commands, nullptr));
        ok(khaoz_gpu_commands_update_buffer(fixture.owner, commands, staging, 0, &payload, sizeof(payload), nullptr));
        ok(khaoz_gpu_commands_end(fixture.owner, commands, nullptr));

        const auto candidate = device_for(fixture.owner);
        const completion_checkpoint_test_gate gate(candidate->route().before_signal_for_tests());
        ok(khaoz_gpu_submit(fixture.owner, commands, &fence, 1, nullptr));
        release_held_completion(fixture, gate);
        fixture.wait();

        khaoz_status status{};
        uint32_t complete{}, bytes{};
        REQUIRE(registry_test_access::completes_with_gate_held(registry(), [&] {
            status =
                khaoz_gpu_buffer_try_read(fixture.owner, staging, fence, 0, &bytes, sizeof(bytes), &complete, nullptr);
        }));
        ok(status);
        REQUIRE(complete == 1);
        CHECK(bytes == payload);

        complete = 0;
        bytes = 0;
        const std::lock_guard held(candidate->state());
        status = std::async(std::launch::async, [&] {
                     return khaoz_gpu_buffer_try_read(fixture.owner, staging, fence, 0, &bytes, sizeof(bytes),
                                                      &complete, nullptr);
                 }).get();
        ok(status);
        REQUIRE(complete == 1);
        CHECK(bytes == payload);
    }

    TEST_CASE("MetalARecordingIsOverBeforeItsCompletionSignals") {
        metal_fixture fixture;
        const auto commands = fixture.list();
        const auto fence = fixture.fence();
        ok(khaoz_gpu_commands_begin(fixture.owner, commands, nullptr));
        const auto lifetime = khaoz::gpu::recording_lifetime({.owner = fixture.owner, .commands = commands}).token;
        ok(khaoz_gpu_commands_end(fixture.owner, commands, nullptr));

        const completion_checkpoint_test_gate gate(device_for(fixture.owner)->route().before_signal_for_tests());
        ok(khaoz_gpu_submit(fixture.owner, commands, &fence, 1, nullptr));
        REQUIRE(gate.entered());
        const auto next = khaoz_gpu_commands_begin(fixture.owner, commands, nullptr);
        const bool over = lifetime.expired();
        gate.release();
        ok(next);
        CHECK(over);
        ok(khaoz_gpu_commands_end(fixture.owner, commands, nullptr));
        fixture.wait();
    }

    TEST_CASE("MetalIdleUploadFenceSurvivesRegistryContention") {
        metal_fixture fixture;
        const auto commands = fixture.list();
        const auto fence = fixture.fence();
        auto description = record<khaoz_gpu_texture_desc>();
        description.width = description.height = description.array_layers = description.mip_levels =
            description.sample_count = 1;
        description.format = abi_u32(KHAOZ_GPU_FORMAT_RGBA8_UNORM);
        description.usage = abi_u32(KHAOZ_GPU_TEXTURE_SAMPLED);
        khaoz_gpu_handle texture{};
        ok(khaoz_gpu_texture_create(fixture.owner, &description, &texture, nullptr));
        auto region = record<khaoz_gpu_texture_region>();
        region.width = region.height = 1;
        constexpr uint32_t pixel = 0xff1256c0;
        ok(khaoz_gpu_texture_update(fixture.owner, texture, &region, &pixel, sizeof(pixel), nullptr));
        ok(khaoz_gpu_commands_begin(fixture.owner, commands, nullptr));
        ok(khaoz_gpu_commands_end(fixture.owner, commands, nullptr));

        const auto candidate = device_for(fixture.owner);
        const completion_checkpoint_test_gate gate(candidate->route().before_signal_for_tests());
        ok(khaoz_gpu_submit(fixture.owner, commands, &fence, 1, nullptr));
        release_held_completion(fixture, gate);
        fixture.wait();
        require_signaled_with_registry_busy(fixture, fence);
        require_signaled_with_state_busy(fixture, candidate, fence);
    }

    TEST_CASE("MetalCompletedFencePollSurvivesRegistryContentionWithoutAnIdleWait") {
        const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
        metal_fixture fixture;
        const auto commands = fixture.list();
        const auto fence = fixture.fence();
        ok(khaoz_gpu_commands_begin(fixture.owner, commands, nullptr));
        ok(khaoz_gpu_commands_end(fixture.owner, commands, nullptr));
        const auto buffer = list_for(fixture.owner, commands)->work->commands;

        const auto candidate = device_for(fixture.owner);
        const completion_checkpoint_test_gate gate(candidate->route().before_signal_for_tests());
        ok(khaoz_gpu_submit(fixture.owner, commands, &fence, 1, nullptr));
        release_held_completion(fixture, gate);
        buffer->waitUntilCompleted();
        require_signaled_with_registry_busy(fixture, fence);
        require_signaled_with_state_busy(fixture, candidate, fence);
    }

    TEST_CASE("MetalTimestampLossDuringClockSamplingSkipsTheCounterRead") {
        metal_completion_fixture device;
        const auto pool = device.timestamps();
        if (pool == 0)
            return;
        device.begin();
        device.arm_timestamp_tail(pool);
        device.end();
        device.submit();
        uint32_t idle{};
        ok(khaoz_gpu_device_wait(device.owner, forever, &idle, nullptr));
        REQUIRE(idle == 1);

        const auto owner = device_for(device.owner);
        const auto native_pool =
            registry().get<khaoz::gpu::timestamp_pool>(device.owner, pool, KHAOZ_GPU_KIND_TIMESTAMP_POOL);
        completion_checkpoint_test_gate clock(owner->timestamp_checkpoints().clock_sampled);
        completion_checkpoint_test_gate buffer(owner->timestamp_checkpoints().counter_read);
        std::array<uint64_t, 2> ticks{23, 29};
        const khaoz_gpu_timestamp_resolve_desc resolve{sizeof(resolve), KHAOZ_GPU_DESCRIPTOR_VERSION, device.fence,
                                                       ticks.data(), static_cast<uint32_t>(ticks.size())};
        khaoz_gpu_timestamp_resolve_result result{sizeof(result), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0, 0};
        khaoz_gpu_refusal refusal{};
        auto poll = std::async(std::launch::async, [&] {
            return khaoz_gpu_timestamp_try_resolve(device.owner, pool, &resolve, &result, &refusal);
        });
        const bool sampling_observed = clock.entered();
        owner->route().publish(4);
        clock.release();
        CHECK(poll.get() == KHAOZ_ERROR_FAULTED);
        REQUIRE(sampling_observed);
        CHECK_FALSE(buffer.try_entered());
        CHECK(native_pool->snapshot().phase == timestamp_phase::pending);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_DEVICE_LOST));
        CHECK((ticks == std::array<uint64_t, 2>{23, 29}));
    }

    TEST_CASE("MetalTimestampTailUsesThePoolsPreparedStageDescriptor") {
        metal_completion_fixture device;
        const auto owner = device_for(device.owner);
        if (!owner->adapter().supportsCounterSampling(MTL::CounterSamplingPointAtStageBoundary)) {
            khaoz::test::skip_case("This GPU has no stage boundary counters. The case runs on a physical Mac.");
            return;
        }
        const auto pool = device.timestamps();
        if (pool == 0)
            return;
        device.begin();
        device.arm_timestamp_tail(pool);
        completion_checkpoint_test_gate descriptor(owner->timestamp_checkpoints().descriptor_requested);
        device.end();
        CHECK_FALSE(descriptor.try_entered());
        device.submit();
        uint32_t idle{};
        ok(khaoz_gpu_device_wait(device.owner, forever, &idle, nullptr));
        CHECK(idle == 1);
    }

    TEST_CASE("MetalTimestampPollSurvivesAnOccupiedReadbackGate" *
              doctest::description("https://github.com/APKiwiOrg/KhaozEngine/issues/2134")) {
        const metal_completion_fixture device;
        const auto pool = device.timestamps();
        if (pool == 0)
            return;
        device.begin();
        device.arm_timestamp_tail(pool);
        device.end();
        device.submit();
        uint32_t idle{};
        ok(khaoz_gpu_device_wait(device.owner, forever, &idle, nullptr));
        REQUIRE(idle == 1);

        uint32_t signaled{};
        ok(khaoz_gpu_fence_signaled(device.owner, device.fence, &signaled, nullptr));
        REQUIRE(signaled == 1);

        std::array<uint64_t, 2> ticks{23, 29};
        auto resolve = record<khaoz_gpu_timestamp_resolve_desc>();
        resolve.fence = device.fence;
        resolve.ticks = ticks.data();
        resolve.tick_capacity = static_cast<uint32_t>(ticks.size());
        auto result = record<khaoz_gpu_timestamp_resolve_result>();
        khaoz_status status{};
        const auto adapter = device_for(device.owner);
        CHECK(mutex_test_access::completes_with_gate_held(adapter->readback_gate(), [&] {
            status = khaoz_gpu_timestamp_try_resolve(device.owner, pool, &resolve, &result, nullptr);
        }));
        ok(status);
        CHECK(result.status == abi_u32(KHAOZ_GPU_TIMESTAMP_READY));
        CHECK(ticks[0] == 0);
        CHECK(ticks[1] >= ticks[0]);
    }

    TEST_CASE("MetalTimestampTailResolvesAndRejectsCompletionLoss") {
        metal_completion_fixture device;
        const auto pool = device.timestamps();
        if (pool == 0)
            return;
        device.begin();
        device.arm_timestamp_tail(pool);
        const auto unused = device.timestamps();
        REQUIRE(unused != 0);
        const khaoz_gpu_timestamp_command_desc arm{sizeof(arm), KHAOZ_GPU_DESCRIPTOR_VERSION, unused,
                                                   abi_u32(KHAOZ_GPU_TIMESTAMP_ARM_FINAL), 1};
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_commands_timestamps(device.owner, device.commands, &arm, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_TIMESTAMP_TAIL_ARMED));
        device.end();
        device.submit();
        uint32_t idle{};
        ok(khaoz_gpu_device_wait(device.owner, forever, &idle, nullptr));
        REQUIRE(idle == 1);

        std::array<uint64_t, 3> ticks{23, 23, 23};
        const khaoz_gpu_timestamp_resolve_desc resolve{sizeof(resolve), KHAOZ_GPU_DESCRIPTOR_VERSION, device.fence,
                                                       ticks.data(), static_cast<uint32_t>(ticks.size())};
        khaoz_gpu_timestamp_resolve_result result{sizeof(result), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0, 0};
        ok(khaoz_gpu_timestamp_try_resolve(device.owner, pool, &resolve, &result, nullptr));
        REQUIRE(result.status == abi_u32(KHAOZ_GPU_TIMESTAMP_READY));
        CHECK(ticks[0] == 0);
        CHECK(ticks[1] >= ticks[0]);
        CHECK(ticks[2] == 23);
        CHECK(std::bit_cast<double>(result.period_bits) > 0);

        device_for(device.owner)->route().publish(4);
        ticks.fill(23);
        khaoz_status status{};
        const auto poll = [&] {
            status = khaoz_gpu_timestamp_try_resolve(device.owner, pool, &resolve, &result, &refusal);
        };
        REQUIRE(registry_test_access::completes_with_gate_held(registry(), poll));
        CHECK(status == KHAOZ_ERROR_FAULTED);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_DEVICE_LOST));
        CHECK((ticks == std::array<uint64_t, 3>{23, 23, 23}));
    }

    TEST_CASE("MetalTimestampInvalidSampleRemainsTerminal") {
        metal_completion_fixture device;
        const auto pool = device.timestamps();
        if (pool == 0)
            return;
        device.begin();
        device.arm_timestamp_tail(pool);
        device.end();
        device.submit();
        uint32_t idle{};
        ok(khaoz_gpu_device_wait(device.owner, forever, &idle, nullptr));
        REQUIRE(idle == 1);

        const auto native_pool =
            registry().get<khaoz::gpu::timestamp_pool>(device.owner, pool, KHAOZ_GPU_KIND_TIMESTAMP_POOL);
        auto& actual = static_cast<khaoz::metal::timestamp_pool&>(*native_pool);
        const auto sample = timestamp_pool_test_access::exchange_first_counter(actual, MTL::CounterErrorValue);
        std::array<uint64_t, 2> ticks{23, 29};
        const khaoz_gpu_timestamp_resolve_desc resolve{sizeof(resolve), KHAOZ_GPU_DESCRIPTOR_VERSION, device.fence,
                                                       ticks.data(), static_cast<uint32_t>(ticks.size())};
        khaoz_gpu_timestamp_resolve_result result{sizeof(result), KHAOZ_GPU_DESCRIPTOR_VERSION, 0, 0, 0};
        ok(khaoz_gpu_timestamp_try_resolve(device.owner, pool, &resolve, &result, nullptr));
        CHECK(result.status == abi_u32(KHAOZ_GPU_TIMESTAMP_INVALID));
        CHECK(result.period_bits == 0);
        CHECK((ticks == std::array<uint64_t, 2>{23, 29}));

        static_cast<void>(timestamp_pool_test_access::exchange_first_counter(actual, sample));
        ok(khaoz_gpu_timestamp_try_resolve(device.owner, pool, &resolve, &result, nullptr));
        CHECK(result.status == abi_u32(KHAOZ_GPU_TIMESTAMP_INVALID));
        CHECK(result.period_bits == 0);
        CHECK((ticks == std::array<uint64_t, 2>{23, 29}));
    }

    TEST_CASE("MetalTimestampSubmissionRetainsARevokedPoolThroughCompletion") {
        const auto autorelease = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
        metal_completion_fixture device;
        const auto pool = device.timestamps();
        if (pool == 0)
            return;
        shared_event_gate gate(device_for(device.owner)->adapter());
        device.begin();
        list_for(device.owner, device.commands)->work->commands->encodeWait(gate.event.get(), 1);
        device.arm_timestamp_tail(pool);
        const std::weak_ptr lifetime =
            registry().get<khaoz::gpu::timestamp_pool>(device.owner, pool, KHAOZ_GPU_KIND_TIMESTAMP_POOL);
        ok(khaoz_gpu_resource_destroy(device.owner, pool, nullptr));
        CHECK_FALSE(lifetime.expired());
        device.end();
        device.submit();
        const bool retained = !lifetime.expired();
        gate.release();
        uint32_t idle{};
        ok(khaoz_gpu_device_wait(device.owner, forever, &idle, nullptr));
        CHECK(idle == 1);
        CHECK(retained);
        CHECK(lifetime.expired());
    }

    TEST_CASE("MetalHeldCopyDoesNotBlockCompletionProbesOrFenceReset") {
        const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
        metal_completion_fixture device;
        const auto candidate = device_for(device.owner);
        shared_event_gate gate(candidate->adapter());
        const khaoz_gpu_buffer_desc desc{sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, 8,
                                         abi_u32(KHAOZ_GPU_BUFFER_STAGING)};
        khaoz_gpu_handle staging{};
        ok(khaoz_gpu_buffer_create(device.owner, &desc, &staging, nullptr));
        device.begin();
        const auto list = list_for(device.owner, device.commands);
        list->work->commands->encodeWait(gate.event.get(), 1);
        const uint32_t payload = 0x527c9b20;
        ok(khaoz_gpu_commands_update_buffer(device.owner, device.commands, staging, 0, &payload, sizeof(payload),
                                            nullptr));
        device.end();
        device.submit();

        uint32_t signaled{1};
        ok(khaoz_gpu_fence_signaled(device.owner, device.fence, &signaled, nullptr));
        CHECK(signaled == 0);
        uint32_t bytes = 0xa5a5a5a5;
        uint32_t result{1};
        ok(khaoz_gpu_buffer_try_read(device.owner, staging, device.fence, 0, &bytes, sizeof(bytes), &result, nullptr));
        CHECK(result == 0);
        CHECK(bytes == 0xa5a5a5a5u);
        for (const auto timeout : {uint64_t{0}, uint64_t{1'000'000}}) {
            ok(khaoz_gpu_device_wait(device.owner, timeout, &result, nullptr));
            CHECK(result == 0);
        }

        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_buffer_update(device.owner, staging, 0, &payload, sizeof(payload), &refusal) ==
              KHAOZ_ERROR_FAULTED);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_DEVICE_STATE));
        CHECK(refusal.subject == staging);
        CHECK(refusal.invalid_value == sizeof(payload));
        constexpr uint32_t disjoint = 0xf920702c;
        ok(khaoz_gpu_buffer_update(device.owner, staging, sizeof(payload), &disjoint, sizeof(disjoint), nullptr));

        ok(khaoz_gpu_fence_reset(device.owner, device.fence, nullptr));
        gate.release();
        ok(khaoz_gpu_device_wait(device.owner, forever, &result, nullptr));
        REQUIRE(result == 1);
        ok(khaoz_gpu_fence_signaled(device.owner, device.fence, &signaled, nullptr));
        CHECK(signaled == 0);
        void* mapped{};
        ok(khaoz_gpu_buffer_map(device.owner, staging, abi_u32(KHAOZ_GPU_MAP_READ), &mapped, nullptr));
        REQUIRE(mapped != nullptr);
        CHECK(static_cast<const uint32_t*>(mapped)[0] == payload);
        CHECK(static_cast<const uint32_t*>(mapped)[1] == disjoint);
        ok(khaoz_gpu_buffer_unmap(device.owner, staging, nullptr));
    }

    TEST_CASE("MetalFiniteDrainDeclinesAnOccupiedStateGate") {
        metal_completion_fixture device;
        const auto candidate = device_for(device.owner);
        device.begin();
        device.end();
        device.submit();
        uint32_t complete{};
        ok(khaoz_gpu_device_wait(device.owner, forever, &complete, nullptr));
        REQUIRE(complete == 1);

        const std::lock_guard held(candidate->state());
        const auto wait_beside_the_gate = [&] {
            ok(std::async(std::launch::async, [&] {
                   return khaoz_gpu_device_wait(device.owner, 1'000'000, &complete, nullptr);
               }).get());
            return complete;
        };
        CHECK(wait_beside_the_gate() == 0);
        candidate->route().publish(2);
        CHECK(wait_beside_the_gate() == 1);
    }

    TEST_CASE("MetalTeardownDrainsTheHeldCommitBeforeRevokingChildren") {
        const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
        metal_completion_fixture device;
        const auto candidate = device_for(device.owner);
        shared_event_gate gate(candidate->adapter());
        khaoz_gpu_handle staging{};
        khaoz_gpu_handle unarmed{};
        const khaoz_gpu_buffer_desc desc{sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, 4,
                                         abi_u32(KHAOZ_GPU_BUFFER_STAGING)};
        ok(khaoz_gpu_buffer_create(device.owner, &desc, &staging, nullptr));
        ok(khaoz_gpu_fence_create(device.owner, &unarmed, nullptr));
        auto storage = buffer_for(device.owner, staging);
        device.begin();
        const auto list = list_for(device.owner, device.commands);
        list->work->commands->encodeWait(gate.event.get(), 1);
        constexpr uint32_t payload = 0xa61bf031;
        ok(khaoz_gpu_commands_update_buffer(device.owner, device.commands, staging, 0, &payload, sizeof(payload),
                                            nullptr));
        device.end();
        device.submit();

        std::shared_ptr<submission> submitted;
        {
            const std::lock_guard lock(candidate->state());
            submitted = candidate->conflicting_work({staging, storage, {0, sizeof(payload)}});
        }
        REQUIRE(submitted != nullptr);
        auto entered_or_closed = dispatch_semaphore_create(0);
        completion_wait_test_access::observe(*submitted->completion, entered_or_closed);
        const auto owner = std::exchange(device.owner, 0);
        auto closing = std::async(std::launch::async, [&] {
            const auto status = khaoz_gpu_device_destroy(owner, nullptr);
            dispatch_semaphore_signal(entered_or_closed);
            return status;
        });
        dispatch_semaphore_wait(entered_or_closed, DISPATCH_TIME_FOREVER);
        const bool waited_for_the_gpu = completion_wait_test_access::was_observed(*submitted->completion);
        uint32_t signaled{1};
        const auto poll = khaoz_gpu_fence_signaled(owner, device.fence, &signaled, nullptr);
        completion_checkpoint_test_gate denied(candidate->test_checkpoints().denied_fence_poll);
        uint32_t racing_signaled{1};
        auto racing_poll = std::async(
            std::launch::async, [&] { return khaoz_gpu_fence_signaled(owner, unarmed, &racing_signaled, nullptr); });
        const bool borrowed_during_drain = denied.entered();
        gate.release();
        const auto status = closing.get();
        denied.release();
        const auto racing_status = racing_poll.get();
        dispatch_release(entered_or_closed);
        ok(status);
        REQUIRE(waited_for_the_gpu);
        ok(poll);
        CHECK(signaled == 0);
        REQUIRE(borrowed_during_drain);
        ok(racing_status);
        CHECK(racing_signaled == 0);
        uint32_t actual{};
        std::memcpy(&actual, storage->contents, sizeof(actual));
        CHECK(actual == payload);
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_fence_signaled(owner, unarmed, &signaled, &refusal) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_STALE));
        CHECK(khaoz_gpu_resource_destroy(owner, staging, &refusal) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_STALE));
    }

    TEST_CASE("MetalWrappedUniformReplaysDeferredWritesAfterUnmap") {
        const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
        metal_completion_fixture device(2);
        const auto owner = device.owner;
        const auto candidate = device_for(owner);
        shared_event_gate gate(candidate->adapter());
        using contents = std::array<uint32_t, 3>;
        constexpr contents initial{0xd753a620, 0x1c6b90f4, 0x2ea8d517};
        constexpr std::array<uint32_t, 2> older{0x7a08f125, 0x63bd4c9a};
        constexpr std::array<uint32_t, 2> newer{0x95e7123f, 0x40dc8ab6};
        constexpr contents updated{older[0], newer[0], newer[1]};
        khaoz_gpu_handle uniform{};
        khaoz_gpu_handle staging{};
        khaoz_gpu_handle wrap{};
        const khaoz_gpu_buffer_desc uniform_desc{sizeof(uniform_desc), KHAOZ_GPU_DESCRIPTOR_VERSION, sizeof(initial),
                                                 abi_u32(KHAOZ_GPU_BUFFER_UNIFORM)};
        const khaoz_gpu_buffer_desc staging_desc{sizeof(staging_desc), KHAOZ_GPU_DESCRIPTOR_VERSION,
                                                 2 * sizeof(initial), abi_u32(KHAOZ_GPU_BUFFER_STAGING)};
        ok(khaoz_gpu_buffer_create(owner, &uniform_desc, &uniform, nullptr));
        ok(khaoz_gpu_buffer_create(owner, &staging_desc, &staging, nullptr));
        ok(khaoz_gpu_commands_create(owner, &wrap, nullptr));
        const auto buffer = buffer_for(owner, uniform);
        ok(khaoz_gpu_buffer_update(owner, uniform, 0, initial.data(), sizeof(initial), nullptr));

        device.begin();
        const auto list = list_for(owner, device.commands);
        list->work->commands->encodeWait(gate.event.get(), 1);
        const byte_range held_window{buffer->stride, sizeof(initial)};
        ok(khaoz_gpu_commands_copy_buffer(owner, device.commands, uniform, 0, staging, 0, sizeof(initial), nullptr));
        device.end();
        device.submit();

        std::shared_ptr<submission> submitted;
        {
            const std::lock_guard lock(candidate->state());
            submitted = candidate->conflicting_work({uniform, buffer, held_window});
        }
        REQUIRE(submitted != nullptr);
        auto entered_or_mapped = dispatch_semaphore_create(0);
        completion_wait_test_access::observe(*submitted->completion, entered_or_mapped);
        void* mapped{};
        auto mapping = std::async(std::launch::async, [&] {
            const auto status = khaoz_gpu_buffer_map(owner, uniform, abi_u32(KHAOZ_GPU_MAP_READ), &mapped, nullptr);
            dispatch_semaphore_signal(entered_or_mapped);
            return status;
        });
        dispatch_semaphore_wait(entered_or_mapped, DISPATCH_TIME_FOREVER);
        const bool reserved_before_waiting = completion_wait_test_access::was_observed(*submitted->completion);
        const auto rotate = khaoz_gpu_commands_begin(owner, wrap, nullptr);
        const std::array updates{
            khaoz_gpu_buffer_update(owner, uniform, 0, older.data(), sizeof(older), nullptr),
            khaoz_gpu_buffer_update(owner, uniform, sizeof(uint32_t), newer.data(), sizeof(newer), nullptr)};
        gate.release();
        const auto map_status = mapping.get();
        dispatch_release(entered_or_mapped);
        REQUIRE(reserved_before_waiting);
        ok(rotate);
        for (const auto update : updates)
            ok(update);
        ok(map_status);
        REQUIRE(mapped != nullptr);
        ok(khaoz_gpu_commands_end(owner, wrap, nullptr));
        ok(khaoz_gpu_commands_begin(owner, wrap, nullptr));

        CHECK(std::memcmp(mapped, initial.data(), sizeof(initial)) == 0);
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_commands_copy_buffer(owner, wrap, uniform, 0, staging, 0, sizeof(initial), &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_USED_WHILE_MAPPED));
        CHECK(refusal.subject == uniform);
        ok(khaoz_gpu_buffer_unmap(owner, uniform, nullptr));
        ok(khaoz_gpu_commands_copy_buffer(owner, wrap, uniform, 0, staging, 0, sizeof(updated), nullptr));
        ok(khaoz_gpu_commands_end(owner, wrap, nullptr));
        ok(khaoz_gpu_submit(owner, wrap, nullptr, 0, nullptr));
        ok(khaoz_gpu_commands_begin(owner, wrap, nullptr));
        ok(khaoz_gpu_commands_copy_buffer(owner, wrap, uniform, 0, staging, sizeof(updated), sizeof(updated), nullptr));
        ok(khaoz_gpu_commands_end(owner, wrap, nullptr));
        ok(khaoz_gpu_fence_reset(owner, device.fence, nullptr));
        ok(khaoz_gpu_submit(owner, wrap, &device.fence, 1, nullptr));
        uint32_t complete{};
        ok(khaoz_gpu_device_wait(owner, forever, &complete, nullptr));
        REQUIRE(complete == 1);
        std::array<contents, 2> actual{};
        ok(khaoz_gpu_buffer_try_read(owner, staging, device.fence, 0, actual.data(), sizeof(actual), &complete,
                                     nullptr));
        REQUIRE(complete == 1);
        CHECK(actual[0] == updated);
        CHECK(actual[1] == updated);
    }

    TEST_CASE("MetalWrappedUniformWaitsForAnEarlierCompletionReceipt") {
        const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
        metal_completion_fixture device(2);
        const auto owner = device.owner;
        const auto candidate = device_for(owner);
        shared_event_gate gate(candidate->adapter());
        khaoz_gpu_handle uniform{};
        khaoz_gpu_handle staging{};
        khaoz_gpu_handle copy{};
        khaoz_gpu_handle wrap{};
        const khaoz_gpu_buffer_desc uniform_desc{sizeof(uniform_desc), KHAOZ_GPU_DESCRIPTOR_VERSION, 4,
                                                 abi_u32(KHAOZ_GPU_BUFFER_UNIFORM)};
        const khaoz_gpu_buffer_desc staging_desc{sizeof(staging_desc), KHAOZ_GPU_DESCRIPTOR_VERSION, 8,
                                                 abi_u32(KHAOZ_GPU_BUFFER_STAGING)};
        ok(khaoz_gpu_buffer_create(owner, &uniform_desc, &uniform, nullptr));
        ok(khaoz_gpu_buffer_create(owner, &staging_desc, &staging, nullptr));
        ok(khaoz_gpu_commands_create(owner, &copy, nullptr));
        ok(khaoz_gpu_commands_create(owner, &wrap, nullptr));
        const auto bytes = buffer_for(owner, staging);
        constexpr uint32_t initial = 0x72fa731a;
        constexpr uint32_t updated = 0x5fb805ec;
        ok(khaoz_gpu_buffer_update(owner, uniform, 0, &initial, sizeof(initial), nullptr));

        device.begin();
        list_for(owner, device.commands)->work->commands->encodeWait(gate.event.get(), 1);
        ok(khaoz_gpu_commands_update_buffer(owner, device.commands, staging, 0, &initial, sizeof(initial), nullptr));
        device.end();
        ok(khaoz_gpu_commands_begin(owner, copy, nullptr));
        ok(khaoz_gpu_commands_copy_buffer(owner, copy, uniform, 0, staging, 4, 4, nullptr));
        ok(khaoz_gpu_commands_end(owner, copy, nullptr));
        ok(khaoz_gpu_commands_begin(owner, wrap, nullptr));
        ok(khaoz_gpu_commands_end(owner, wrap, nullptr));
        device.submit();

        auto delayed = std::make_shared<completion_signal>();
        {
            const std::lock_guard lock(candidate->state());
            const auto predecessor = candidate->conflicting_work({staging, bytes, {0, 4}});
            REQUIRE(predecessor != nullptr);
            const std::lock_guard admission(candidate->readback_gate());
            predecessor->completion = delayed;
        }

        auto& checkpoints = candidate->test_checkpoints();
        completion_checkpoint_test_gate before_publication(checkpoints.before_publication);
        completion_checkpoint_test_gate after_publication(checkpoints.after_publication);
        completion_checkpoint_test_gate waiting_for_publication(checkpoints.waiting_for_publication);
        auto submitting =
            std::async(std::launch::async, [&] { return khaoz_gpu_submit(owner, copy, nullptr, 0, nullptr); });
        const bool held_before_publication = before_publication.entered();
        std::shared_ptr<submission> successor;
        {
            const std::lock_guard lock(candidate->state());
            successor = candidate->conflicting_work({staging, bytes, {4, 4}});
        }
        const auto update = khaoz_gpu_buffer_update(owner, uniform, 0, &updated, sizeof(updated), nullptr);
        auto entered_or_claimed = dispatch_semaphore_create(0);
        completion_wait_test_access::observe(*delayed, entered_or_claimed);
        auto claim = std::async(std::launch::async, [&] {
            const auto status = khaoz_gpu_commands_begin(owner, wrap, nullptr);
            dispatch_semaphore_signal(entered_or_claimed);
            return status;
        });
        const bool claim_waited_for_publication = waiting_for_publication.entered();
        before_publication.release();
        const bool held_after_publication = after_publication.entered();
        gate.release();
        const auto guard_ns = std::chrono::duration_cast<std::chrono::nanoseconds>(schedule_guard).count();
        const bool successor_completed =
            successor && successor->completion->wait(dispatch_time(DISPATCH_TIME_NOW, guard_ns));
        const bool reached_prefix =
            dispatch_semaphore_wait(entered_or_claimed, dispatch_time(DISPATCH_TIME_NOW, guard_ns)) == 0;
        delayed->signal();
        const bool claimed_during_submit =
            reached_prefix && claim.wait_for(schedule_guard) == std::future_status::ready;
        after_publication.release();
        const auto submit_status = submitting.get();
        const auto claim_status = claim.get();
        dispatch_release(entered_or_claimed);
        ok(submit_status);
        ok(update);
        REQUIRE(held_before_publication);
        REQUIRE(claim_waited_for_publication);
        REQUIRE(held_after_publication);
        REQUIRE(successor_completed);
        ok(claim_status);
        CHECK(claimed_during_submit);

        ok(khaoz_gpu_commands_copy_buffer(owner, wrap, uniform, 0, staging, 0, 4, nullptr));
        ok(khaoz_gpu_commands_end(owner, wrap, nullptr));
        ok(khaoz_gpu_fence_reset(owner, device.fence, nullptr));
        ok(khaoz_gpu_submit(owner, wrap, &device.fence, 1, nullptr));
        uint32_t complete{};
        ok(khaoz_gpu_device_wait(owner, forever, &complete, nullptr));
        REQUIRE(complete == 1);
        uint32_t actual{};
        ok(khaoz_gpu_buffer_try_read(owner, staging, device.fence, 0, &actual, sizeof(actual), &complete, nullptr));
        REQUIRE(complete == 1);
        CHECK(actual == updated);
    }

    TEST_CASE("MetalCountersCountOnlyTheWaitsThatBlock") {
        const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
        metal_completion_fixture device(2);
        const auto owner = device.owner;
        const auto candidate = device_for(owner);
        khaoz_gpu_handle uniform{}, staging{}, wrap{};
        khaoz_gpu_buffer_desc desc{sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, 4, abi_u32(KHAOZ_GPU_BUFFER_STAGING)};
        ok(khaoz_gpu_buffer_create(owner, &desc, &staging, nullptr));
        desc.usage = abi_u32(KHAOZ_GPU_BUFFER_UNIFORM);
        ok(khaoz_gpu_buffer_create(owner, &desc, &uniform, nullptr));
        ok(khaoz_gpu_commands_create(owner, &wrap, nullptr));
        const auto storage = buffer_for(owner, staging);
        const auto read = [&] {
            auto counters = record<khaoz_gpu_device_counters>();
            ok(khaoz_gpu_device_read_counters(owner, &counters, nullptr));
            CHECK(counters.frames_begun == 0);
            CHECK(counters.acquire_wait_count == 0);
            return counters;
        };
        // Runs the body against one held submission and releases that once the body waits for it.
        const auto while_held = [&](auto body) {
            shared_event_gate gate(candidate->adapter());
            device.begin();
            list_for(owner, device.commands)->work->commands->encodeWait(gate.event.get(), 1);
            ok(khaoz_gpu_commands_copy_buffer(owner, device.commands, uniform, 0, staging, 0, desc.size_bytes,
                                              nullptr));
            device.end();
            ok(khaoz_gpu_fence_reset(owner, device.fence, nullptr));
            device.submit();
            uint32_t complete{1};
            ok(khaoz_gpu_device_wait(owner, 0, &complete, nullptr));
            CHECK(complete == 0);
            std::shared_ptr<submission> submitted;
            {
                const std::lock_guard lock(candidate->state());
                submitted = candidate->conflicting_work({staging, storage, {0, desc.size_bytes}});
            }
            REQUIRE(submitted != nullptr);
            auto entered_or_done = dispatch_semaphore_create(0);
            completion_wait_test_access::observe(*submitted->completion, entered_or_done);
            auto running = std::async(std::launch::async, [&] {
                const auto status = body();
                dispatch_semaphore_signal(entered_or_done);
                return status;
            });
            dispatch_semaphore_wait(entered_or_done, DISPATCH_TIME_FOREVER);
            const bool waited = completion_wait_test_access::was_observed(*submitted->completion);
            gate.release();
            const auto status = running.get();
            dispatch_release(entered_or_done);
            REQUIRE(waited);
            ok(status);
        };
        const auto drain = [&] {
            uint32_t complete{};
            return khaoz_gpu_device_wait(owner, forever, &complete, nullptr);
        };

        ok(drain());
        CHECK(read().drain_count == 0);
        while_held(drain);
        const auto drained = read();
        CHECK(drained.drain_count == 1);
        CHECK(drained.drain_ns > 0);
        CHECK(drained.backpressure_stall_count == 0);

        while_held([&] {
            ok(khaoz_gpu_commands_begin(owner, wrap, nullptr));
            ok(khaoz_gpu_commands_end(owner, wrap, nullptr));
            return khaoz_gpu_commands_begin(owner, wrap, nullptr);
        });
        const auto stalled = read();
        CHECK(stalled.backpressure_stall_count == 1);
        CHECK(stalled.backpressure_stall_ns > 0);
        CHECK(stalled.drain_count == drained.drain_count);
        CHECK(stalled.drain_ns == drained.drain_ns);

        // The update waits for the held work, and so does the map before it can write that update.
        void* mapped{};
        while_held([&] {
            constexpr uint32_t payload = 1;
            ok(khaoz_gpu_buffer_update(owner, uniform, 0, &payload, sizeof(payload), nullptr));
            return khaoz_gpu_buffer_map(owner, uniform, abi_u32(KHAOZ_GPU_MAP_READ), &mapped, nullptr);
        });
        ok(khaoz_gpu_buffer_unmap(owner, uniform, nullptr));
        CHECK(read().drain_count == drained.drain_count + 1);
    }

    TEST_CASE("MetalLossLatchesTheFirstFaultAndRevokesSubmission") {
        metal_completion_fixture device;
        const auto candidate = device_for(device.owner);
        device.begin();
        device.end();
        candidate->route().publish(4);
        candidate->route().publish(8);

        device.submit();
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_submit(device.owner, device.commands, nullptr, 0, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_NOT_SEALED));
        for (uint32_t frame = 0; frame < 4; ++frame) {
            device.begin();
            device.end();
            ok(khaoz_gpu_submit(device.owner, device.commands, &device.fence, 1, &refusal));
            CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_DEVICE_LOST));
            CHECK(refusal.driver_result == 4);
        }

        khaoz_gpu_device_info_v3 info{};
        info.size = sizeof(info);
        info.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        ok(khaoz_gpu_device_describe_v3(device.owner, &info, nullptr));
        CHECK(info.legacy.device_lost == 1);
        uint32_t signaled{};
        ok(khaoz_gpu_fence_signaled(device.owner, device.fence, &signaled, nullptr));
        CHECK(signaled == 1);
        ok(khaoz_gpu_resource_destroy(device.owner, device.fence, nullptr));
        const auto owner = std::exchange(device.owner, 0);
        ok(khaoz_gpu_device_destroy(owner, &refusal));
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_DEVICE_LOST));
        CHECK(refusal.driver_result == 4);
        CHECK_FALSE(candidate->route().enabled());
        CHECK(khaoz_gpu_resource_destroy(owner, device.commands, &refusal) == KHAOZ_ERROR_STALE_HANDLE);
    }

    TEST_CASE("MetalLossWhileRecordingLeavesNothingToCatch") {
        const metal_fixture device;
        const auto candidate = device_for(device.owner);
        const auto list = device.list();
        const auto fence = device.fence();
        const auto staging = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_STAGING));
        const auto uniform = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_UNIFORM));
        const uint32_t before = 23;
        ok(khaoz_gpu_buffer_update(device.owner, staging, 0, &before, sizeof(before), nullptr));
        ok(khaoz_gpu_commands_begin(device.owner, list, nullptr));
        ok(khaoz_gpu_commands_copy_buffer(device.owner, list, uniform, 0, staging, 4, 4, nullptr));
        const uint32_t after = 47;
        const auto written = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_UNIFORM));
        ok(khaoz_gpu_buffer_update(device.owner, written, 0, &before, sizeof(before), nullptr));
        ok(khaoz_gpu_commands_update_buffer(device.owner, list, written, 0, &after, sizeof(after), nullptr));

        CHECK(candidate->route().loss() == std::nullopt);
        candidate->route().publish(2, "The GPU reset the device.");
        const auto check_loss = [](const khaoz_gpu_refusal& refusal) {
            CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_DEVICE_LOST));
            CHECK(refusal.driver_result == 2);
            REQUIRE(refusal.driver_call != nullptr);
            CHECK(std::string_view{refusal.driver_call} == "addCompletedHandler (a submitted command buffer)");
        };

        khaoz_gpu_refusal refusal{};
        ok(khaoz_gpu_commands_update_buffer(device.owner, list, uniform, 0, &after, sizeof(after), &refusal));
        check_loss(refusal);
        ok(khaoz_gpu_commands_copy_buffer(device.owner, list, uniform, 0, staging, 0, 4, &refusal));
        check_loss(refusal);
        const khaoz_gpu_dispatch_desc groups{sizeof(groups), KHAOZ_GPU_DESCRIPTOR_VERSION, 1, 1, 1};
        ok(khaoz_gpu_commands_dispatch(device.owner, list, &groups, &refusal));
        check_loss(refusal);
        ok(khaoz_gpu_commands_end(device.owner, list, &refusal));
        check_loss(refusal);
        ok(khaoz_gpu_submit(device.owner, list, &fence, 1, &refusal));
        check_loss(refusal);
        ok(khaoz_gpu_buffer_update(device.owner, uniform, 0, &after, sizeof(after), &refusal));
        check_loss(refusal);

        uint32_t complete{};
        ok(khaoz_gpu_device_wait(device.owner, 0, &complete, &refusal));
        CHECK(complete == 1);
        check_loss(refusal);
        device.wait();
        ok(khaoz_gpu_device_drain_for_close(device.owner, forever, &refusal));
        check_loss(refusal);

        // Metal memory outlives the loss, so a map gives the bytes and a fenced read still refuses.
        for (const auto buffer : {staging, written}) {
            void* mapped{};
            ok(khaoz_gpu_buffer_map(device.owner, buffer, abi_u32(KHAOZ_GPU_MAP_READ), &mapped, nullptr));
            REQUIRE(mapped != nullptr);
            CHECK(*static_cast<const uint32_t*>(mapped) == before);
            ok(khaoz_gpu_buffer_unmap(device.owner, buffer, nullptr));
        }
        uint32_t value{};
        CHECK(khaoz_gpu_buffer_try_read(device.owner, staging, fence, 0, &value, sizeof(value), &complete, &refusal) ==
              KHAOZ_ERROR_FAULTED);
        check_loss(refusal);
        ok(khaoz_gpu_resource_destroy(device.owner, device.buffer(abi_u32(KHAOZ_GPU_BUFFER_VERTEX)), nullptr));

        auto loss = record<khaoz_gpu_device_loss>();
        ok(khaoz_gpu_device_read_loss(device.owner, &loss, nullptr));
        CHECK(loss.lost == 1);
        CHECK(loss.driver_result == 2);
        CHECK(std::string_view{loss.detail} == "The GPU reset the device.");
    }

    TEST_CASE("MetalLossEndsAMapThatWaitsForTheGpu") {
        const metal_fixture device;
        const auto candidate = device_for(device.owner);
        const auto staging = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_STAGING));
        const auto storage = buffer_for(device.owner, staging);
        const auto list = device.list();
        ok(khaoz_gpu_commands_begin(device.owner, list, nullptr));
        const auto held = NS::TransferPtr(candidate->adapter().newSharedEvent());
        list_for(device.owner, list)->work->buffer().encodeWait(held.get(), 1);
        constexpr uint32_t payload = 1;
        ok(khaoz_gpu_commands_update_buffer(device.owner, list, staging, 0, &payload, sizeof(payload), nullptr));
        ok(khaoz_gpu_commands_end(device.owner, list, nullptr));
        ok(khaoz_gpu_submit(device.owner, list, nullptr, 0, nullptr));
        // The GPU never finishes this signal, so only the loss can end the map.
        auto delayed = std::make_shared<completion_signal>();
        {
            const std::lock_guard lock(candidate->state());
            const auto submitted = candidate->conflicting_work({staging, storage, {0, sizeof(payload)}});
            REQUIRE(submitted != nullptr);
            const std::lock_guard admission(candidate->readback_gate());
            submitted->completion = delayed;
        }
        held->setSignaledValue(1);

        void* mapped{};
        khaoz_gpu_refusal loss{};
        auto entered_or_mapped = dispatch_semaphore_create(0);
        completion_wait_test_access::observe(*delayed, entered_or_mapped);
        std::atomic_bool returned{};
        auto map = std::async(std::launch::async, [&] {
            const auto status =
                khaoz_gpu_buffer_map(device.owner, staging, abi_u32(KHAOZ_GPU_MAP_READ), &mapped, &loss);
            returned = true;
            dispatch_semaphore_signal(entered_or_mapped);
            return status;
        });
        dispatch_semaphore_wait(entered_or_mapped, DISPATCH_TIME_FOREVER);
        const bool waited = completion_wait_test_access::was_observed(*delayed);
        candidate->route().publish(2);
        // One wait can still begin on a check from before the loss. A second one has ignored it.
        for (uint32_t waits = 0; waits < 2 && !returned; ++waits) {
            completion_wait_test_access::observe(*delayed, entered_or_mapped);
            dispatch_semaphore_wait(entered_or_mapped, DISPATCH_TIME_FOREVER);
        }
        const bool ended_by_loss = returned;
        completion_wait_test_access::observe(*delayed, nullptr);
        delayed->signal();
        const auto status = map.get();
        dispatch_release(entered_or_mapped);
        REQUIRE(waited);
        CHECK(ended_by_loss);
        ok(status);
        CHECK(mapped != nullptr);
        CHECK(loss.reason == KHAOZ_GPU_REASON_DEVICE_LOST);
        ok(khaoz_gpu_buffer_unmap(device.owner, staging, nullptr));
    }
}
