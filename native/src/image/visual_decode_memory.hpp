#pragma once

#include "khaoz/khaoz_image.h"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <limits>
#include <new>

namespace khaoz::image {

enum class AllocationFailure : uint8_t { none, limit, system };

class DecodeMemory;
inline thread_local DecodeMemory* current_memory = nullptr;

class DecodeMemory {
  public:
    explicit DecodeMemory(uint64_t limit) noexcept : limit_(limit), previous_(current_memory) { current_memory = this; }

    ~DecodeMemory() {
        while (first_ != nullptr) {
            release(first_ + 1);
        }
        current_memory = previous_;
    }

    DecodeMemory(const DecodeMemory&) = delete;
    DecodeMemory& operator=(const DecodeMemory&) = delete;

    bool reserve_output(uint64_t bytes) noexcept {
        if (!admit(bytes)) {
            return false;
        }
        output_ = bytes;
        combined_peak_ = bytes;
        return true;
    }

    void* allocate(size_t bytes) noexcept {
        if (bytes > std::numeric_limits<size_t>::max() - sizeof(Allocation)) {
            refuse_limit(std::numeric_limits<uint64_t>::max());
            return nullptr;
        }
        const size_t total = sizeof(Allocation) + bytes;
        if (!admit(total)) {
            return nullptr;
        }
        void* storage = ::operator new(total, std::nothrow);
        if (storage == nullptr) {
            if (failure_ == AllocationFailure::none) {
                failure_ = AllocationFailure::system;
            }
            return nullptr;
        }
        auto* block = new (storage) Allocation{bytes, nullptr, first_};
        if (first_ != nullptr) {
            first_->previous = block;
        }
        first_ = block;
        live_ += total;
        native_peak_ = std::max(native_peak_, live_);
        combined_peak_ = std::max(combined_peak_, live_ + output_);
        return block + 1;
    }

    void release(void* data) noexcept {
        if (data == nullptr) {
            return;
        }
        Allocation* block = allocation(data);
        if (block->previous != nullptr) {
            block->previous->next = block->next;
        } else {
            first_ = block->next;
        }
        if (block->next != nullptr) {
            block->next->previous = block->previous;
        }
        live_ -= sizeof(Allocation) + block->size;
        ::operator delete(block);
    }

    void* reallocate(void* data, size_t bytes) noexcept {
        void* replacement = allocate(bytes);
        if (replacement != nullptr && data != nullptr) {
            std::memcpy(replacement, data, std::min(allocation(data)->size, bytes));
            release(data);
        }
        return replacement;
    }

    static size_t size(void* data) noexcept { return allocation(data)->size; }

    uint64_t native_peak() const noexcept { return native_peak_; }
    uint64_t combined_peak() const noexcept { return combined_peak_; }
    uint64_t required_peak() const noexcept { return required_peak_; }
    AllocationFailure failure() const noexcept { return failure_; }

  private:
    struct alignas(std::max_align_t) Allocation {
        size_t size;
        Allocation* previous;
        Allocation* next;
    };

    static_assert(sizeof(Allocation) <= KHAOZ_IMAGE_ALLOCATION_HEADER_BYTES);

    static Allocation* allocation(void* data) noexcept { return static_cast<Allocation*>(data) - 1; }

    bool admit(uint64_t bytes) noexcept {
        const uint64_t occupied = live_ + output_;
        if (bytes <= limit_ - occupied) {
            return true;
        }
        const uint64_t ceiling = std::numeric_limits<uint64_t>::max();
        refuse_limit(bytes > ceiling - occupied ? ceiling : bytes + occupied);
        return false;
    }

    void refuse_limit(uint64_t required) noexcept {
        failure_ = AllocationFailure::limit;
        required_peak_ = std::max(required_peak_, required);
    }

    uint64_t limit_;
    DecodeMemory* previous_;
    Allocation* first_ = nullptr;
    uint64_t live_ = 0;
    uint64_t output_ = 0;
    uint64_t native_peak_ = 0;
    uint64_t combined_peak_ = 0;
    uint64_t required_peak_ = 0;
    AllocationFailure failure_ = AllocationFailure::none;
};

} // namespace khaoz::image
