#include "gpu/metal/api.hpp"
#include "gpu_test_device.hpp"

#include <array>
#include <future>

using namespace khaoz::gpu;
using namespace khaoz::gpu::test;
using namespace khaoz::metal;

namespace khaoz::metal {

class completion_wait_test_access {
  public:
    static void observe(completion_signal& signal, dispatch_semaphore_t entered) {
        signal.wait_observer_.store(entered);
    }

    static bool was_observed(const completion_signal& signal) {
        return signal.wait_observer_.load() == nullptr;
    }
};

} // namespace khaoz::metal

namespace {

class metal_completion_fixture {
  public:
    metal_completion_fixture() {
        khaoz_gpu_device_diagnostic_desc request{};
        request.size = sizeof(request);
        request.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        request.legacy.size = sizeof(request.legacy);
        request.legacy.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        request.backend = abi_u32(KHAOZ_GPU_BACKEND_METAL);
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

    khaoz_gpu_handle owner{};
    khaoz_gpu_handle commands{};
    khaoz_gpu_handle fence{};
};

struct shared_event_gate {
    NS::SharedPtr<MTL::SharedEvent> event;

    explicit shared_event_gate(MTL::Device& adapter) : event(NS::TransferPtr(adapter.newSharedEvent())) {
        REQUIRE(event.get() != nullptr);
    }

    ~shared_event_gate() {
        if (event)
            event->setSignaledValue(1);
    }

    void release() {
        event->setSignaledValue(1);
        event.reset();
    }
};

} // namespace

TEST_SUITE("GpuMetal") {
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
        ok(khaoz_gpu_commands_update_buffer(device.owner, device.commands, staging, 0, &payload, sizeof(payload), nullptr));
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
        CHECK(khaoz_gpu_buffer_update(device.owner, staging, 0, &payload, sizeof(payload), &refusal) == KHAOZ_ERROR_FAULTED);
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

    TEST_CASE("MetalCompletionProbesDeclineAnOccupiedStateGate") {
        metal_completion_fixture device;
        const auto candidate = device_for(device.owner);
        const khaoz_gpu_buffer_desc desc{sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, 4,
                                         abi_u32(KHAOZ_GPU_BUFFER_STAGING)};
        khaoz_gpu_handle staging{};
        ok(khaoz_gpu_buffer_create(device.owner, &desc, &staging, nullptr));
        device.begin();
        device.end();
        device.submit();
        uint32_t complete{};
        ok(khaoz_gpu_device_wait(device.owner, forever, &complete, nullptr));
        REQUIRE(complete == 1);

        const std::lock_guard lock(candidate->state());
        const auto observed = std::async(std::launch::async, [&] {
            uint32_t signaled{1};
            uint32_t ready{1};
            uint32_t drained{1};
            uint32_t bytes{0xa5a5a5a5};
            const auto poll = khaoz_gpu_fence_signaled(device.owner, device.fence, &signaled, nullptr);
            const auto read = khaoz_gpu_buffer_try_read(device.owner, staging, device.fence,
                                                        0, &bytes, sizeof(bytes), &ready, nullptr);
            const auto wait = khaoz_gpu_device_wait(device.owner, 1'000'000, &drained, nullptr);
            return std::array{static_cast<uint32_t>(poll), signaled, static_cast<uint32_t>(read), ready,
                              static_cast<uint32_t>(wait), drained, bytes};
        }).get();
        constexpr std::array<uint32_t, 7> expected{0, 0, 0, 0, 0, 0, 0xa5a5a5a5};
        CHECK(observed == expected);
    }

    TEST_CASE("MetalTeardownDrainsTheHeldCommitBeforeRevokingChildren") {
        const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
        metal_completion_fixture device;
        const auto candidate = device_for(device.owner);
        shared_event_gate gate(candidate->adapter());
        khaoz_gpu_handle staging{};
        const khaoz_gpu_buffer_desc desc{sizeof(desc), KHAOZ_GPU_DESCRIPTOR_VERSION, 4,
                                         abi_u32(KHAOZ_GPU_BUFFER_STAGING)};
        ok(khaoz_gpu_buffer_create(device.owner, &desc, &staging, nullptr));
        auto storage = buffer_for(device.owner, staging);
        device.begin();
        const auto list = list_for(device.owner, device.commands);
        list->work->commands->encodeWait(gate.event.get(), 1);
        constexpr uint32_t payload = 0xa61bf031;
        ok(khaoz_gpu_commands_update_buffer(device.owner, device.commands, staging, 0, &payload, sizeof(payload), nullptr));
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
        gate.release();
        const auto status = closing.get();
        dispatch_release(entered_or_closed);
        ok(status);
        REQUIRE(waited_for_the_gpu);
        uint32_t actual{};
        std::memcpy(&actual, storage->contents, sizeof(actual));
        CHECK(actual == payload);
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_resource_destroy(owner, staging, &refusal) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_STALE));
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
        CHECK(khaoz_gpu_commands_begin(device.owner, device.commands, &refusal) == KHAOZ_ERROR_FAULTED);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_DEVICE_LOST));
        CHECK(refusal.driver_result == 4);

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
        CHECK(khaoz_gpu_device_destroy(owner, &refusal) == KHAOZ_ERROR_FAULTED);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_DEVICE_LOST));
        CHECK(refusal.driver_result == 4);
        CHECK_FALSE(candidate->route().enabled());
        CHECK(khaoz_gpu_resource_destroy(owner, device.commands, &refusal) == KHAOZ_ERROR_STALE_HANDLE);
    }
}
