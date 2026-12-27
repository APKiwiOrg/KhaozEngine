#include "gpu/metal/api.hpp"
#include "gpu_metal_event_gate.hpp"
#include "gpu_metal_fixture.hpp"
#include "gpu_upload_block_case.hpp"

using namespace khaoz::gpu::test;

TEST_SUITE("GpuMetal") {
    TEST_CASE("MetalUploadBlocksReturnAfterCompletionOrDiscard") {
        const metal_fixture device;
        const upload_block_case uploads(device.owner);
        shared_event_gate held(khaoz::metal::device_for(device.owner)->adapter());
        const auto base = uploads.capacity();
        const auto first = uploads.begin();
        khaoz::metal::list_for(device.owner, first)->work->buffer().encodeWait(held.event.get(), 1);
        uploads.record_write(first, 19);
        uploads.submit(first);
        const auto second = uploads.begin();
        const auto abandoned = uploads.begin();
        uploads.record_write(second, 20);
        uploads.record_write(abandoned, 21);
        CHECK(uploads.capacity() - base == 3 * uploads.capacity_per_block);
        uploads.discard(abandoned);
        uploads.discard(second);
        held.release();
        device.wait();
        uploads.expect_bytes(19);
        uploads.expect_three_reusable_blocks();
    }
}
