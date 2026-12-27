#pragma once

#include "gpu/upload_blocks.hpp"
#include "gpu_records.hpp"
#include "gpu_test_device.hpp"

#include <array>
#include <vector>

namespace khaoz::gpu::test {

// Each frame writes one streamed block's worth of bytes and copies them out to its own result.
class upload_block_case {
  public:
    static constexpr uint32_t in_flight = 3;
    static constexpr uint32_t frames = in_flight + 1;
    static constexpr uint64_t capacity_per_block = uint64_t{512} * 1024;

    explicit upload_block_case(khaoz_gpu_handle owner) : owner_(owner) {
        auto desc = record<khaoz_gpu_buffer_desc>();
        desc.size_bytes = bytes;
        desc.usage = abi_u32(KHAOZ_GPU_BUFFER_VERTEX);
        ok(khaoz_gpu_buffer_create(owner_, &desc, &target_, nullptr));
        desc.usage = abi_u32(KHAOZ_GPU_BUFFER_STAGING);
        for (auto& result : results_)
            ok(khaoz_gpu_buffer_create(owner_, &desc, &result, nullptr));
        for (auto& fence : fences_)
            ok(khaoz_gpu_fence_create(owner_, &fence, nullptr));
    }

    khaoz_gpu_handle begin() const {
        khaoz_gpu_handle list{};
        ok(khaoz_gpu_commands_create(owner_, &list, nullptr));
        ok(khaoz_gpu_commands_begin(owner_, list, nullptr));
        return list;
    }

    // NOLINTNEXTLINE(bugprone-easily-swappable-parameters): a test reads them as frame then value.
    void record_write(khaoz_gpu_handle list, uint32_t frame, uint32_t value) const {
        const std::vector payload(bytes / sizeof(value), value);
        ok(khaoz_gpu_commands_update_buffer(owner_, list, target_, 0, payload.data(), bytes, nullptr));
        ok(khaoz_gpu_commands_copy_buffer(owner_, list, target_, 0, results_.at(frame), 0, bytes, nullptr));
        ok(khaoz_gpu_commands_end(owner_, list, nullptr));
    }

    void submit(khaoz_gpu_handle list, uint32_t frame) const {
        ok(khaoz_gpu_fence_reset(owner_, fences_.at(frame), nullptr));
        ok(khaoz_gpu_submit(owner_, list, &fences_.at(frame), 1, nullptr));
    }

    bool completed(uint32_t frame) const {
        uint32_t signaled{};
        ok(khaoz_gpu_fence_signaled(owner_, fences_.at(frame), &signaled, nullptr));
        return signaled == 1;
    }

    void discard(khaoz_gpu_handle list) const { ok(khaoz_gpu_resource_destroy(owner_, list, nullptr)); }

    // NOLINTNEXTLINE(bugprone-easily-swappable-parameters): a test reads them as frame then value.
    void expect_bytes(uint32_t frame, uint32_t value) const {
        uint32_t first{}, last{}, ready{};
        const auto result = results_.at(frame);
        const auto fence = fences_.at(frame);
        ok(khaoz_gpu_buffer_try_read(owner_, result, fence, 0, &first, sizeof(first), &ready, nullptr));
        REQUIRE(ready == 1);
        ok(khaoz_gpu_buffer_try_read(owner_, result, fence, bytes - sizeof(last), &last, sizeof(last), &ready,
                                     nullptr));
        REQUIRE(ready == 1);
        CHECK(first == value);
        CHECK(last == value);
    }

    // Recordings open together. The pool holds a free block for each, so no buffer is made.
    std::array<khaoz_gpu_handle, in_flight> record_open(uint32_t value) const {
        const auto before = capacity();
        const std::array lists{begin(), begin(), begin()};
        for (uint32_t frame = 0; frame < in_flight; ++frame)
            record_write(lists.at(frame), frame, value + frame);
        CHECK(capacity() == before);
        return lists;
    }

    // The reported capacity falls back once the device has seen enough submissions without a use.
    template <class Finish> void expect_release_when_unused(uint64_t base, Finish finish) const {
        CHECK(capacity() > base);
        khaoz_gpu_handle list{};
        ok(khaoz_gpu_commands_create(owner_, &list, nullptr));
        for (uint64_t submission = 0; submission < upload_blocks<uint32_t>::unused_submissions; ++submission) {
            ok(khaoz_gpu_commands_begin(owner_, list, nullptr));
            ok(khaoz_gpu_commands_end(owner_, list, nullptr));
            ok(khaoz_gpu_submit(owner_, list, nullptr, 0, nullptr));
            if (submission % 16 == 15)
                finish();
        }
        finish();
        CHECK(capacity() == base);
    }

    // A load puts more small blocks in flight than the pool keeps. The streamed frame's block still gets in.
    template <class Hold, class Finish> void expect_room_after_load(Hold hold, Finish finish) const {
        std::array<khaoz_gpu_handle, 40> loads{};
        for (auto& list : loads)
            list = begin();
        hold(loads.front());
        for (const auto list : loads) {
            const uint32_t value = 7;
            ok(khaoz_gpu_commands_update_buffer(owner_, list, target_, 0, &value, sizeof(value), nullptr));
            ok(khaoz_gpu_commands_end(owner_, list, nullptr));
        }
        for (const auto list : loads)
            ok(khaoz_gpu_submit(owner_, list, nullptr, 0, nullptr));
        finish();
        for (uint32_t frame = 0; frame < 5; ++frame) {
            const auto list = begin();
            const auto before = capacity();
            record_write(list, 0, 50 + frame);
            if (frame >= 2)
                CHECK(capacity() == before);
            submit(list, 0);
            finish();
            expect_bytes(0, 50 + frame);
        }
    }

    uint64_t capacity() const {
        auto memory = record<khaoz_gpu_device_memory>();
        ok(khaoz_gpu_device_read_memory(owner_, &memory, nullptr));
        return memory.staging_capacity_bytes;
    }

  private:
    static constexpr uint32_t bytes = 498432;
    khaoz_gpu_handle owner_;
    khaoz_gpu_handle target_{};
    std::array<khaoz_gpu_handle, frames> results_{};
    std::array<khaoz_gpu_handle, frames> fences_{};
};

} // namespace khaoz::gpu::test
