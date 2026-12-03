#include <doctest/doctest.h>

#include "gpu/dispatch.hpp"
#include "gpu/vulkan/device.hpp"
#include "gpu_registry_test_access.hpp"

#include <bit>
#include <future>
#include <utility>

namespace {
using namespace khaoz::gpu;

class counter_backend final : public backend_device {
  public:
    backend_kind backend() const noexcept override { return backend_kind::vulkan; }
    void require_call(khaoz_gpu_handle) override {}
};

khaoz_gpu_device_counters counter_output() {
    khaoz_gpu_device_counters result{};
    result.size = sizeof(result);
    result.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    return result;
}
class counter_slot {
  public:
    explicit counter_slot(bool native_device = false) {
        std::shared_ptr<backend_device> backend;
        if (native_device)
            backend = std::make_shared<khaoz::vulkan::device>();
        else
            backend = std::make_shared<counter_backend>();
        token = registry().add_device(std::move(backend), &values);
    }
    ~counter_slot() {
        call(nullptr, [&] { revoke(); });
    }
    counter_slot(const counter_slot&) = delete;
    counter_slot& operator=(const counter_slot&) = delete;

    void revoke() {
        if (token != 0)
            registry().detach_device(std::exchange(token, 0));
    }

    khaoz_gpu_handle token{};
    device_counter_values* values{};
};
} // namespace

TEST_SUITE("GpuCounterContract") {
    TEST_CASE("CounterReadDoesNotTakeTheRegistryGate") {
        device_counter_values* counters{};
        const auto owner = registry().add_device(std::make_shared<counter_backend>(), &counters);
        counters->defer(1);
        auto snapshot = counter_output();
        khaoz_status status{};
        const bool completed = registry_test_access::completes_with_gate_held(
            registry(), [&] { status = khaoz_gpu_device_read_counters(owner, &snapshot, nullptr); });
        registry().detach_device(owner);
        CHECK(completed);
        CHECK(status == KHAOZ_OK);
        CHECK(snapshot.off_timeline_deferred == 1);
        CHECK(snapshot.off_timeline_outstanding == 1);
    }

    TEST_CASE("CounterReadPreservesRefusedOutput") {
        auto snapshot = counter_output();
        snapshot.drain_count = 42;
        khaoz_gpu_refusal refusal{};
        SUBCASE("short header") { snapshot.size--; }
        SUBCASE("wrong version") { snapshot.version++; }
        CHECK(khaoz_gpu_device_read_counters(0, &snapshot, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_DESCRIPTOR));
        CHECK(snapshot.drain_count == 42);
    }

    TEST_CASE("CounterReadRejectsAnOldGeneration") {
        counter_slot expired;
        const auto original = expired.token;
        auto* const storage = expired.values;
        storage->defer(1);
        std::promise<void> inspected;
        std::promise<void> resume;
        auto resume_read = resume.get_future();
        auto snapshot = counter_output();
        snapshot.off_timeline_deferred = 42;
        khaoz_gpu_refusal refusal{};
        auto read = std::async(std::launch::async, [&] {
            return call(&refusal, [&] {
                snapshot = registry_test_access::read_counters(registry(), original, [&] {
                    inspected.set_value();
                    resume_read.wait();
                });
            });
        });
        inspected.get_future().wait();
        expired.revoke();
        counter_slot successor;
        successor.values->defer(2);
        resume.set_value();
        CHECK(read.get() == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_STALE));
        CHECK(refusal.subject == original);
        CHECK(snapshot.off_timeline_deferred == 42);
        CHECK(successor.values == storage);
        CHECK(khaoz_gpu_device_read_counters(successor.token, &snapshot, nullptr) == KHAOZ_OK);
        CHECK(snapshot.off_timeline_deferred == 2);
        CHECK(snapshot.off_timeline_outstanding == 2);
    }

    TEST_CASE("CounterReadDoesNotTakeTheDeviceGates") {
        counter_slot slot(true);
        const auto device = registry().get<khaoz::vulkan::device>(0, slot.token, KHAOZ_GPU_KIND_DEVICE);
        auto* gate = &device->mutex;
        SUBCASE("device state") {}
        SUBCASE("submission admission") { gate = &device->submission_gate; }

        slot.values->defer(1);
        auto snapshot = counter_output();
        khaoz_status status{};
        const bool completed = mutex_test_access::completes_with_gate_held(
            *gate, [&] { status = khaoz_gpu_device_read_counters(slot.token, &snapshot, nullptr); });
        CHECK(completed);
        CHECK(status == KHAOZ_OK);
        CHECK(snapshot.off_timeline_deferred == 1);
    }

    TEST_CASE("CounterReadPreservesHistoryAcrossFaultAndLoss") {
        counter_slot slot;
        slot.values->drains.record(wait_counter::clock::now());
        auto before = counter_output();
        REQUIRE(khaoz_gpu_device_read_counters(slot.token, &before, nullptr) == KHAOZ_OK);
        REQUIRE(before.drain_count == 1);
        const auto check_history = [&] {
            auto snapshot = counter_output();
            CHECK(khaoz_gpu_device_read_counters(slot.token, &snapshot, nullptr) == KHAOZ_OK);
            CHECK(snapshot.drain_count == before.drain_count);
            CHECK(snapshot.drain_ns == before.drain_ns);
        };

        constexpr auto fault = std::bit_cast<uint32_t>(static_cast<int32_t>(VK_ERROR_UNKNOWN));
        constexpr auto loss = std::bit_cast<uint32_t>(static_cast<int32_t>(VK_ERROR_DEVICE_LOST));
        registry().set_device_fault(slot.token, {fault, false});
        check_history();
        registry().set_device_fault(slot.token, {loss, true});
        check_history();
    }
}
