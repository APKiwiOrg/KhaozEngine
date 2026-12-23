#include "gpu/metal/api.hpp"
#include "gpu_metal_checkpoint_gate.hpp"
#include "gpu_metal_event_gate.hpp"
#include "gpu_metal_fixture.hpp"

#include <algorithm>
#include <array>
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
        const bool submit_held = during_submit.entered();
        auto writing = std::async(std::launch::async, [&] {
            return khaoz_gpu_buffer_update(owner, uniform, 0, updated.data(), sizeof(updated), nullptr);
        });
        const bool returned = writing.wait_for(schedule_guard) == std::future_status::ready;
        completion_checkpoint_test_gate for_publication(candidate->test_checkpoints().waiting_for_publication);
        auto mapping = std::async(std::launch::async, [&] { return read_bytes<contents>(owner, uniform); });
        const bool map_slept = for_publication.entered();
        during_submit.release();
        const auto submitted = submitting.get();
        gate.release();
        const auto written = writing.get();
        REQUIRE(submit_held);
        ok(submitted);
        ok(written);
        CHECK(returned);
        CHECK(map_slept);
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
}
