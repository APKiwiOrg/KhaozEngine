#include "gpu/metal/api.hpp"
#include "gpu_metal_checkpoint_gate.hpp"
#include "gpu_metal_event_gate.hpp"
#include "gpu_metal_fixture.hpp"

#include <algorithm>
#include <array>
#include <atomic>
#include <future>

using namespace khaoz::gpu;
using namespace khaoz::gpu::test;
using namespace khaoz::metal;

namespace {

using contents = std::array<uint32_t, 4>;

constexpr uint32_t frames_in_flight = 3;
constexpr contents initial{0x10213243, 0x54657687, 0x98a9bacb, 0xdcedfe0f};
constexpr contents updated{0x8f1e2d3c, 0x4b5a6978, 0x8796a5b4, 0xc3d2e1f0};

template <class T> T read_bytes(khaoz_gpu_handle owner, khaoz_gpu_handle buffer) {
    void* mapped{};
    ok(khaoz_gpu_buffer_map(owner, buffer, abi_u32(KHAOZ_GPU_MAP_READ), &mapped, nullptr));
    REQUIRE(mapped != nullptr);
    T result{};
    std::memcpy(result.data(), mapped, sizeof(result));
    ok(khaoz_gpu_buffer_unmap(owner, buffer, nullptr));
    return result;
}

} // namespace

TEST_SUITE("GpuMetal") {
    TEST_CASE("MetalUniformWriteDuringASubmitReachesEveryFrameSegment") {
        const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
        metal_fixture device(frames_in_flight);
        const auto owner = device.owner;
        const auto candidate = device_for(owner);
        shared_event_gate gate(candidate->adapter());
        const auto uniform = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_UNIFORM));
        auto desc = record<khaoz_gpu_buffer_desc>();
        desc.size_bytes = (1 + frames_in_flight) * sizeof(contents);
        desc.usage = abi_u32(KHAOZ_GPU_BUFFER_STAGING);
        khaoz_gpu_handle staging{};
        ok(khaoz_gpu_buffer_create(owner, &desc, &staging, nullptr));
        ok(khaoz_gpu_buffer_update(owner, uniform, 0, initial.data(), sizeof(initial), nullptr));

        const auto read_uniform = [&](khaoz_gpu_handle list, uint32_t index) {
            ok(khaoz_gpu_commands_copy_buffer(owner, list, uniform, 0, staging, index * sizeof(contents),
                                              sizeof(contents), nullptr));
            ok(khaoz_gpu_commands_end(owner, list, nullptr));
        };
        const auto first = device.list();
        ok(khaoz_gpu_commands_begin(owner, first, nullptr));
        list_for(owner, first)->work->commands->encodeWait(gate.event.get(), 1);
        read_uniform(first, 0);

        completion_checkpoint_test_gate during_submit(candidate->test_checkpoints().before_publication);
        auto submitting =
            std::async(std::launch::async, [&] { return khaoz_gpu_submit(owner, first, nullptr, 0, nullptr); });
        during_submit.wait_until_entered();
        auto& publication_wait = candidate->test_checkpoints().waiting_for_publication;
        const completion_checkpoint_test_gate waiting_or_written(publication_wait);
        std::atomic_bool returned{};
        auto writing = std::async(std::launch::async, [&] {
            const auto status = khaoz_gpu_buffer_update(owner, uniform, 0, updated.data(), sizeof(updated), nullptr);
            returned = true;
            publication_wait.signal();
            return status;
        });
        waiting_or_written.wait_until_entered();
        const bool written_during_submit = returned;
        if (!written_during_submit) {
            during_submit.release();
            gate.release();
        }
        REQUIRE(written_during_submit);

        const completion_checkpoint_test_gate map_waiting(publication_wait);
        auto mapping = std::async(std::launch::async, [&] { return read_bytes<contents>(owner, uniform); });
        map_waiting.wait_until_entered();
        during_submit.release();
        const auto submitted = submitting.get();
        gate.release();
        ok(submitted);
        ok(writing.get());
        CHECK(mapping.get() == updated);

        std::array<bool, frames_in_flight> visited{};
        for (uint32_t frame = 0; frame < frames_in_flight; ++frame) {
            const auto list = device.list();
            ok(khaoz_gpu_commands_begin(owner, list, nullptr));
            visited.at(list_for(owner, list)->work->segment) = true;
            read_uniform(list, 1 + frame);
            ok(khaoz_gpu_submit(owner, list, nullptr, 0, nullptr));
        }
        CHECK(std::ranges::all_of(visited, [](bool seen) { return seen; }));
        const auto seen = read_bytes<std::array<contents, 1 + frames_in_flight>>(owner, staging);
        CHECK(seen.front() == initial);
        for (uint32_t frame = 0; frame < frames_in_flight; ++frame) {
            CAPTURE(frame);
            CHECK(seen.at(1 + frame) == updated);
        }
    }

    TEST_CASE("MetalUniformWriteReachesAnUnsubmittedListOnABusySegment") {
        const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
        bool dropped = false;
        SUBCASE("The write waits for the submitted list and reaches the open one") {}
        SUBCASE("A dropped list no longer holds the write") { dropped = true; }
        metal_fixture device(2);
        const auto owner = device.owner;
        const auto candidate = device_for(owner);
        shared_event_gate gate(candidate->adapter());
        const auto uniform = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_UNIFORM));
        ok(khaoz_gpu_buffer_update(owner, uniform, 0, initial.data(), sizeof(initial), nullptr));
        const std::array lists{device.list(), device.list(), device.list()};
        auto desc = record<khaoz_gpu_buffer_desc>();
        desc.size_bytes = static_cast<uint32_t>(lists.size() * sizeof(contents));
        desc.usage = abi_u32(KHAOZ_GPU_BUFFER_STAGING);
        khaoz_gpu_handle staging{};
        ok(khaoz_gpu_buffer_create(owner, &desc, &staging, nullptr));

        for (const auto list : lists)
            ok(khaoz_gpu_commands_begin(owner, list, nullptr));
        REQUIRE(list_for(owner, lists[0])->work->segment == list_for(owner, lists[2])->work->segment);
        list_for(owner, lists[0])->work->commands->encodeWait(gate.event.get(), 1);
        for (uint32_t index = 0; index < lists.size(); ++index) {
            ok(khaoz_gpu_commands_copy_buffer(owner, lists.at(index), uniform, 0, staging, index * sizeof(contents),
                                              sizeof(contents), nullptr));
            ok(khaoz_gpu_commands_end(owner, lists.at(index), nullptr));
        }
        if (dropped)
            ok(khaoz_gpu_resource_destroy(owner, lists[2], nullptr));
        ok(khaoz_gpu_submit(owner, lists[0], nullptr, 0, nullptr));
        std::shared_ptr<submission> submitted;
        {
            const std::lock_guard lock(candidate->state());
            submitted = candidate->conflicting_work({staging, buffer_for(owner, staging), {0, sizeof(contents)}});
        }
        REQUIRE(submitted != nullptr);

        auto waiting_or_written = dispatch_semaphore_create(0);
        completion_wait_test_access::observe(*submitted->completion, waiting_or_written);
        auto writing = std::async(std::launch::async, [&] {
            const auto status = khaoz_gpu_buffer_update(owner, uniform, 0, updated.data(), sizeof(updated), nullptr);
            dispatch_semaphore_signal(waiting_or_written);
            return status;
        });
        dispatch_semaphore_wait(waiting_or_written, DISPATCH_TIME_FOREVER);
        const bool waited = completion_wait_test_access::was_observed(*submitted->completion);
        completion_wait_test_access::observe(*submitted->completion, nullptr);
        gate.release();
        const auto written = writing.get();
        dispatch_release(waiting_or_written);
        ok(written);
        CHECK(waited == !dropped);
        auto counters = record<khaoz_gpu_device_counters>();
        ok(khaoz_gpu_device_read_counters(owner, &counters, nullptr));
        CHECK(counters.backpressure_stall_count == (dropped ? 0 : 1));

        ok(khaoz_gpu_submit(owner, lists[1], nullptr, 0, nullptr));
        if (!dropped)
            ok(khaoz_gpu_submit(owner, lists[2], nullptr, 0, nullptr));
        const auto seen = read_bytes<std::array<contents, lists.size()>>(owner, staging);
        CHECK(seen[0] == initial);
        CHECK(seen[1] == updated);
        if (!dropped)
            CHECK(seen[2] == updated);
    }
}
