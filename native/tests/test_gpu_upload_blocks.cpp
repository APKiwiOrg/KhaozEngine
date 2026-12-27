#include "gpu/upload_blocks.hpp"

#include <doctest/doctest.h>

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
        pool_type::recording first, overflow, oversized;
        uint32_t created{};
        const auto allocate = [&](uint64_t) { return ++created; };
        constexpr uint64_t limit = uint64_t{8} * 1024 * 1024;
        const auto keep = first.take(pool, {limit, 4}, allocate).buffer;
        const auto drop = overflow.take(pool, {limit, 4}, allocate).buffer;
        const auto huge = oversized.take(pool, {limit + 1, 4}, allocate).buffer;
        CHECK(pool_type::block_size(limit + 1) == limit + 1);
        pool.advance(10);
        oversized.recycle(pool);
        first.recycle(pool);
        overflow.recycle(pool);

        pool.advance(265);
        CHECK(first.take(pool, {limit, 4}, allocate).buffer == keep);
        CHECK(overflow.take(pool, {limit, 4}, allocate).buffer != drop);
        CHECK(oversized.take(pool, {limit + 1, 4}, allocate).buffer != huge);
        first.recycle(pool);
        pool.advance(520);
        CHECK(first.take(pool, {limit, 4}, allocate).buffer == keep);
        first.recycle(pool);
        pool.advance(776);
        CHECK(first.take(pool, {limit, 4}, allocate).buffer != keep);
    }
}
