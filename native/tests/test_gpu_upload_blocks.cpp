#include "gpu/upload_blocks.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstdint>

using pool_type = khaoz::gpu::upload_blocks<uint32_t>;

TEST_SUITE("GpuUploadBlocks") {
    TEST_CASE("UploadBlocksChooseTheSmallestFitAndPackAlignedWrites") {
        pool_type pool;
        pool_type::recording small, large;
        uint32_t created{};
        const auto allocate = [&](uint64_t) { return ++created; };
        const auto small_id = small.take(pool, {3, 4}, allocate).buffer;
        const auto packed = small.take(pool, {13, 16}, allocate);
        CHECK(packed.buffer == small_id);
        CHECK(packed.offset == 16);
        constexpr uint64_t streamed = 498432;
        const auto large_id = large.take(pool, {streamed, 4}, allocate).buffer;
        CHECK(pool_type::block_size(3) == pool_type::minimum_bytes);
        CHECK(pool_type::block_size(streamed) == 512 * 1024);
        small.recycle(pool);
        large.recycle(pool);

        const auto fitting = small.take(pool, {100, 4}, allocate);
        CHECK(fitting.buffer == small_id);
        CHECK(fitting.offset == 0);
        CHECK(large.take(pool, {streamed, 4}, allocate).buffer == large_id);
    }

    TEST_CASE("UploadBlocksRespectTheFreeLimitAndExpireAfterUnusedSubmissions") {
        pool_type pool;
        pool_type::recording first, second, oversized;
        uint32_t created{};
        const auto allocate = [&](uint64_t) { return ++created; };
        constexpr uint64_t limit = uint64_t{8} * 1024 * 1024;
        const auto older = first.take(pool, {limit, 4}, allocate).buffer;
        const auto newer = second.take(pool, {limit, 4}, allocate).buffer;
        const auto huge = oversized.take(pool, {limit + 1, 4}, allocate).buffer;
        CHECK(pool_type::block_size(limit + 1) == limit + 1);
        first.recycle(pool);
        pool.advance(10);
        second.recycle(pool);
        oversized.recycle(pool);

        pool.advance(265);
        CHECK(first.take(pool, {limit, 4}, allocate).buffer == newer);
        CHECK(second.take(pool, {limit, 4}, allocate).buffer != older);
        CHECK(oversized.take(pool, {limit + 1, 4}, allocate).buffer != huge);
        first.recycle(pool);
        pool.advance(520);
        CHECK(first.take(pool, {limit, 4}, allocate).buffer == newer);
        first.recycle(pool);
        pool.advance(776);
        CHECK(first.take(pool, {limit, 4}, allocate).buffer != newer);
    }

    TEST_CASE("UploadBlocksMakeRoomByPushingOutTheLongestWaiting") {
        pool_type pool;
        uint32_t created{};
        const auto allocate = [&](uint64_t) { return ++created; };
        constexpr uint64_t mebibyte = uint64_t{1} << 20u;
        constexpr uint64_t streamed = 498432;

        // A load fills the pool with small blocks, each returned later than the one before.
        std::array<pool_type::recording, 32> load;
        std::array<uint32_t, 32> small{};
        for (size_t i = 0; i < load.size(); ++i)
            small.at(i) = load.at(i).take(pool, {3, 4}, allocate).buffer;
        for (size_t i = 0; i < load.size(); ++i) {
            pool.advance(i + 1);
            load.at(i).recycle(pool);
        }
        pool_type::recording frame, oversized;
        const auto streamed_block = frame.take(pool, {streamed, 4}, allocate).buffer;
        frame.recycle(pool);
        oversized.take(pool, {8 * mebibyte + 1, 4}, allocate);
        oversized.recycle(pool);
        const auto made = created;
        CHECK(frame.take(pool, {streamed, 4}, allocate).buffer == streamed_block);
        // Two small blocks made the room, the two that had waited longest.
        for (size_t i = 2; i < load.size(); ++i)
            CHECK(load.at(i).take(pool, {3, 4}, allocate).buffer > small.at(1));
        CHECK(created == made);
        load.at(0).take(pool, {3, 4}, allocate);
        CHECK(created == made + 1);

        // Two blocks waited equally long, so the smaller one leaves.
        pool.clear();
        pool_type::recording large, medium, last, newcomer;
        const auto large_block = large.take(pool, {4 * mebibyte, 4}, allocate).buffer;
        medium.take(pool, {2 * mebibyte, 4}, allocate);
        last.take(pool, {2 * mebibyte, 4}, allocate);
        newcomer.take(pool, {streamed, 4}, allocate);
        large.recycle(pool);
        medium.recycle(pool);
        pool.advance(100);
        last.recycle(pool);
        newcomer.recycle(pool);
        CHECK(large.take(pool, {4 * mebibyte, 4}, allocate).buffer == large_block);
    }
}
