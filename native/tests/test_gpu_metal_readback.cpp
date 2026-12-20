#include "gpu/metal/api.hpp"
#include "gpu_metal_checkpoint_gate.hpp"
#include "gpu_metal_fixture.hpp"
#include "gpu_registry_test_access.hpp"

#include <future>

using namespace khaoz::gpu;
using namespace khaoz::gpu::test;
using namespace khaoz::metal;

namespace {

constexpr auto completion_regression = "https://github.com/APKiwiOrg/KhaozEngine/issues/2134";

struct fenced_staging {
    const metal_fixture fixture;
    const khaoz_gpu_handle staging = fixture.buffer(abi_u32(KHAOZ_GPU_BUFFER_STAGING));
    const khaoz_gpu_handle fence = fixture.fence();
    static constexpr uint32_t payload = 0xf920702c;

    fenced_staging() {
        const auto commands = fixture.list();
        ok(khaoz_gpu_commands_begin(fixture.owner, commands, nullptr));
        ok(khaoz_gpu_commands_update_buffer(fixture.owner, commands, staging, 0, &payload, sizeof(payload), nullptr));
        ok(khaoz_gpu_commands_end(fixture.owner, commands, nullptr));
        ok(khaoz_gpu_submit(fixture.owner, commands, &fence, 1, nullptr));
        fixture.wait();
    }

    khaoz_status read(uint32_t offset, uint32_t& bytes, uint32_t& complete) const {
        return khaoz_gpu_buffer_try_read(fixture.owner, staging, fence, offset, &bytes, sizeof(bytes), &complete,
                                         nullptr);
    }
};

} // namespace

TEST_SUITE("GpuMetal") {
    TEST_CASE("MetalRevokedMapCleanupDoesNotBlockCompletionProbes" * doctest::description(completion_regression)) {
        const fenced_staging data;
        const auto owner = data.fixture.owner;
        const auto adapter = device_for(owner);
        const auto revoked = data.fixture.buffer(abi_u32(KHAOZ_GPU_BUFFER_STAGING));
        uint32_t bytes{}, complete{};
        ok(data.read(0, bytes, complete));
        REQUIRE(complete == 1);
        REQUIRE(bytes == data.payload);

        const completion_checkpoint_test_gate reserved(adapter->test_checkpoints().buffer_map_reserved);
        auto& registry_gate = registry_test_access::gate(registry());
        void* address{};
        khaoz_gpu_refusal refusal{};
        auto map = std::async(std::launch::async, [&] {
            const auto status = khaoz_gpu_buffer_map(owner, revoked, abi_u32(KHAOZ_GPU_MAP_READ), &address, &refusal);
            mutex_test_access::complete(registry_gate);
            return status;
        });
        reserved.wait_until_entered();
        const auto revoke_status = khaoz_gpu_resource_destroy(owner, revoked, nullptr);
        std::unique_lock held(registry_gate);
        mutex_test_access::arm(registry_gate);
        reserved.release();
        static_cast<void>(mutex_test_access::outcome(registry_gate));
        uint32_t signaled{};
        khaoz_status fence_status{}, read_status{};
        complete = bytes = 0;
        const bool probed = mutex_test_access::completes_before_contention(
            adapter->readback_gate(),
            [&] {
                fence_status = khaoz_gpu_fence_signaled(owner, data.fence, &signaled, nullptr);
                read_status = data.read(0, bytes, complete);
            },
            [&] { held.unlock(); });
        const auto map_status = map.get();
        mutex_test_access::disarm(registry_gate);

        ok(revoke_status);
        CHECK(map_status == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_STALE));
        CHECK(refusal.subject == revoked);
        CHECK(address == nullptr);
        CHECK(probed);
        ok(fence_status);
        ok(read_status);
        CHECK(signaled == 1);
        CHECK(complete == 1);
        CHECK(bytes == data.payload);
    }

    TEST_CASE("MetalFiniteDrainDeclinesAnOccupiedReadbackGate" * doctest::description(completion_regression)) {
        const metal_fixture fixture;
        const auto adapter = device_for(fixture.owner);
        uint32_t complete{};
        const auto wait = [&] { return khaoz_gpu_device_wait(fixture.owner, 0, &complete, nullptr); };
        ok(wait());
        REQUIRE(complete == 1);

        SUBCASE("Idle queue") {}
        SUBCASE("Queued setup") {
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
        }

        khaoz_status status{};
        const bool probed =
            mutex_test_access::completes_with_gate_held(adapter->readback_gate(), [&] { status = wait(); });
        CHECK(probed);
        ok(status);
        CHECK(complete == 0);
        fixture.wait();
    }

    TEST_CASE("MetalFencedReadbackExcludesOverlappingHostWrites" * doctest::description(completion_regression)) {
        const fenced_staging data;
        const auto owner = data.fixture.owner;
        const auto adapter = device_for(owner);
        const completion_checkpoint_test_gate reserved(adapter->test_checkpoints().buffer_write_reserved);
        constexpr uint32_t next = 0x527c9b20;
        auto update = std::async(std::launch::async, [&] {
            return khaoz_gpu_buffer_update(owner, data.staging, sizeof(next), &next, sizeof(next), nullptr);
        });
        reserved.wait_until_entered();
        uint32_t untouched = 17, overlapping{1};
        const auto overlap_status = data.read(sizeof(next), untouched, overlapping);
        uint32_t bytes{}, disjoint{};
        const auto disjoint_status = data.read(0, bytes, disjoint);
        reserved.release();
        ok(update.get());

        ok(overlap_status);
        CHECK(overlapping == 0);
        CHECK(untouched == 17);
        ok(disjoint_status);
        CHECK(disjoint == 1);
        CHECK(bytes == data.payload);
        ok(data.read(sizeof(next), bytes, overlapping));
        CHECK(overlapping == 1);
        CHECK(bytes == next);
    }
}
