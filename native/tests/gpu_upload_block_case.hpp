#pragma once

#include "gpu_records.hpp"
#include "gpu_test_device.hpp"

#include <array>
#include <vector>

namespace khaoz::gpu::test {

class upload_block_case {
  public:
    explicit upload_block_case(khaoz_gpu_handle owner) : owner_(owner) {
        auto desc = record<khaoz_gpu_buffer_desc>();
        desc.size_bytes = bytes;
        desc.usage = abi_u32(KHAOZ_GPU_BUFFER_VERTEX);
        ok(khaoz_gpu_buffer_create(owner_, &desc, &target_, nullptr));
        desc.usage = abi_u32(KHAOZ_GPU_BUFFER_STAGING);
        ok(khaoz_gpu_buffer_create(owner_, &desc, &result_, nullptr));
        ok(khaoz_gpu_fence_create(owner_, &fence_, nullptr));
    }

    khaoz_gpu_handle begin() const {
        khaoz_gpu_handle list{};
        ok(khaoz_gpu_commands_create(owner_, &list, nullptr));
        ok(khaoz_gpu_commands_begin(owner_, list, nullptr));
        return list;
    }

    void record_write(khaoz_gpu_handle list, uint32_t value) const {
        const std::vector payload(bytes / sizeof(value), value);
        ok(khaoz_gpu_commands_update_buffer(owner_, list, target_, 0, payload.data(), bytes, nullptr));
        ok(khaoz_gpu_commands_copy_buffer(owner_, list, target_, 0, result_, 0, bytes, nullptr));
        ok(khaoz_gpu_commands_end(owner_, list, nullptr));
    }

    void submit(khaoz_gpu_handle list) const { ok(khaoz_gpu_submit(owner_, list, &fence_, 1, nullptr)); }

    void discard(khaoz_gpu_handle list) const { ok(khaoz_gpu_resource_destroy(owner_, list, nullptr)); }

    void expect_bytes(uint32_t value) const {
        uint32_t first{}, last{}, ready{};
        ok(khaoz_gpu_buffer_try_read(owner_, result_, fence_, 0, &first, sizeof(first), &ready, nullptr));
        REQUIRE(ready == 1);
        ok(khaoz_gpu_buffer_try_read(owner_, result_, fence_, bytes - sizeof(last), &last, sizeof(last), &ready,
                                     nullptr));
        REQUIRE(ready == 1);
        CHECK(first == value);
        CHECK(last == value);
    }

    void expect_three_reusable_blocks() const {
        const auto before = capacity();
        const std::array lists{begin(), begin(), begin()};
        for (const auto list : lists)
            record_write(list, 23);
        CHECK(capacity() == before);
        for (const auto list : lists)
            discard(list);
    }

    uint64_t capacity() const {
        auto memory = record<khaoz_gpu_device_memory>();
        ok(khaoz_gpu_device_read_memory(owner_, &memory, nullptr));
        return memory.staging_capacity_bytes;
    }

    static constexpr uint64_t capacity_per_block = 512 * 1024;

  private:
    static constexpr uint32_t bytes = 498432;
    khaoz_gpu_handle owner_;
    khaoz_gpu_handle target_{}, result_{}, fence_{};
};

} // namespace khaoz::gpu::test
