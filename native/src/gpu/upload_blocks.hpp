#pragma once

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <mutex>
#include <utility>
#include <vector>

namespace khaoz::gpu {

template <typename Buffer> class upload_blocks {
  public:
    static constexpr uint64_t minimum_bytes = uint64_t{256} * 1024;
    static constexpr uint64_t free_limit = uint64_t{8} * 1024 * 1024;
    // A steady frame keeps its blocks: three frames in flight can each submit dozens of times inside this count.
    static constexpr uint64_t unused_submissions = 256;

    // A block above the free limit is never kept, so rounding it up would only waste memory.
    static constexpr uint64_t block_size(uint64_t length) noexcept {
        return length > free_limit ? length : std::bit_ceil(std::max(minimum_bytes, length));
    }

  private:
    struct block {
        Buffer buffer;
        uint64_t size{};
        uint64_t cursor{};
    };
    struct free_block {
        block storage;
        uint64_t returned{};
    };
    // Blocks leaving the pool. Declared ahead of the lock, so their buffers are freed outside it.
    using released = std::array<block, free_limit / minimum_bytes>;

  public:
    struct slice {
        const Buffer& buffer;
        uint64_t offset;
    };
    struct request {
        uint64_t length;
        uint64_t alignment;
    };

    class recording {
      public:
        template <typename Allocate> slice take(upload_blocks& pool, request wanted, Allocate allocate) {
            const auto [length, alignment] = wanted;
            for (auto& entry : blocks_) {
                const auto start = (entry.cursor + alignment - 1) & ~(alignment - 1);
                if (start + length <= entry.size) {
                    entry.cursor = start + length;
                    return {entry.buffer, start};
                }
            }
            blocks_.emplace_back();
            try {
                blocks_.back() = pool.acquire(length, allocate);
            } catch (...) {
                blocks_.pop_back();
                throw;
            }
            blocks_.back().cursor = length;
            return {blocks_.back().buffer, 0};
        }

        void recycle(upload_blocks& pool) noexcept {
            for (auto& entry : blocks_)
                pool.recycle(entry);
            blocks_.clear();
        }

        bool empty() const noexcept { return blocks_.empty(); }

      private:
        std::vector<block> blocks_;
    };

    void advance(uint64_t completed) noexcept {
        released expired{};
        const std::lock_guard lock(gate_);
        through_ = std::max(through_, completed);
        size_t count{};
        for (size_t i = 0; i < free_count_;) {
            if (through_ - free_[i].returned >= unused_submissions)
                expired[count++] = remove(i);
            else
                ++i;
        }
    }

    void clear() noexcept {
        released dropped{};
        const std::lock_guard lock(gate_);
        for (size_t count{}; free_count_ != 0; ++count)
            dropped[count] = remove(free_count_ - 1);
    }

  private:
    template <typename Allocate> block acquire(uint64_t length, Allocate allocate) {
        {
            const std::lock_guard lock(gate_);
            size_t best = free_count_;
            for (size_t i = 0; i < free_count_; ++i) {
                const auto size = free_[i].storage.size;
                if (size >= length && (best == free_count_ || size < free_[best].storage.size))
                    best = i;
            }
            if (best != free_count_)
                return remove(best);
        }
        const auto size = block_size(length);
        return {allocate(size), size, 0};
    }

    // A block that stays behind is freed by its recording.
    void recycle(block& entry) noexcept {
        if (entry.size > free_limit)
            return;
        released pushed_out{};
        const std::lock_guard lock(gate_);
        for (size_t count{}; entry.size > free_limit - free_bytes_; ++count)
            pushed_out[count] = remove(longest_waiting());
        entry.cursor = 0;
        free_bytes_ += entry.size;
        free_[free_count_++] = {std::move(entry), through_};
    }

    // Equal waits give up the smaller block first.
    size_t longest_waiting() const noexcept {
        size_t oldest{};
        for (size_t i = 1; i < free_count_; ++i) {
            const auto& candidate = free_[i];
            const auto& chosen = free_[oldest];
            if (candidate.returned < chosen.returned ||
                (candidate.returned == chosen.returned && candidate.storage.size < chosen.storage.size))
                oldest = i;
        }
        return oldest;
    }

    block remove(size_t index) noexcept {
        auto entry = std::move(free_[index].storage);
        free_bytes_ -= entry.size;
        --free_count_;
        if (index != free_count_)
            free_[index] = std::move(free_[free_count_]);
        return entry;
    }

    std::mutex gate_;
    std::array<free_block, free_limit / minimum_bytes> free_{};
    size_t free_count_{};
    uint64_t free_bytes_{};
    uint64_t through_{};
};

} // namespace khaoz::gpu
