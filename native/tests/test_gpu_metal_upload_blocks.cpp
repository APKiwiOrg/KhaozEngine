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
        constexpr auto blocks = upload_block_case::in_flight * upload_block_case::capacity_per_block;

        // Each frame waits for its own event value, so the GPU holds all of them.
        for (uint32_t frame = 0; frame < upload_block_case::in_flight; ++frame) {
            const auto list = uploads.begin();
            khaoz::metal::list_for(device.owner, list)->work->buffer().encodeWait(held.event.get(), frame + 1);
            uploads.record_write(list, frame, 19 + frame);
            uploads.submit(list, frame);
        }
        CHECK(uploads.capacity() - base == blocks);

        held.signal(1);
        // The next frame takes the slot of the first, so begin returns once that one has completed.
        const auto next = uploads.begin();
        CHECK(uploads.completed(0));
        CHECK_FALSE(uploads.completed(1));
        CHECK_FALSE(uploads.completed(2));
        CHECK(uploads.capacity() - base == blocks);
        uploads.record_write(next, upload_block_case::in_flight, 19 + upload_block_case::in_flight);
        CHECK(uploads.capacity() - base == blocks);
        uploads.submit(next, upload_block_case::in_flight);
        held.signal(upload_block_case::in_flight);
        device.wait();
        for (uint32_t frame = 0; frame < upload_block_case::frames; ++frame)
            uploads.expect_bytes(frame, 19 + frame);

        for (const auto list : uploads.record_open(30))
            uploads.discard(list);
        const auto open = uploads.record_open(40);
        for (uint32_t frame = 0; frame < upload_block_case::in_flight; ++frame)
            uploads.submit(open.at(frame), frame);
        device.wait();
        for (uint32_t frame = 0; frame < upload_block_case::in_flight; ++frame)
            uploads.expect_bytes(frame, 40 + frame);
        CHECK(uploads.capacity() - base == blocks);

        uploads.expect_release_when_unused(base, [&] { device.wait(); });
        constexpr uint64_t load_value = upload_block_case::frames + 1;
        uploads.expect_room_after_load(
            [&](khaoz_gpu_handle list) {
                khaoz::metal::list_for(device.owner, list)->work->buffer().encodeWait(held.event.get(), load_value);
            },
            [&] {
                held.signal(load_value);
                device.wait();
            });
    }
}
