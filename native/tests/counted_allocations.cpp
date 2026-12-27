#include "counted_allocations.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdlib>
#include <cstring>
#include <limits>
#include <memory>
#include <new>
#include <optional>

// They have a file of their own because GCC warns about a mismatched free where it inlines only the delete:
// https://gcc.gnu.org/bugzilla/show_bug.cgi?id=103993

namespace {
thread_local std::size_t allocations = 0;
thread_local std::ptrdiff_t live = 0;
thread_local std::optional<std::size_t> left_before_failure;
thread_local std::ptrdiff_t live_size = 0;
thread_local std::ptrdiff_t peak_size = 0;

struct allocation_header {
    void* block;
    std::size_t bytes;
};

void* allocate(std::size_t bytes, std::align_val_t requested_alignment) {
    const auto alignment = static_cast<std::size_t>(requested_alignment);
    if (left_before_failure) {
        if (*left_before_failure == 0) {
            left_before_failure.reset();
            throw std::bad_alloc();
        }
        --*left_before_failure;
    }
    const std::size_t payload = std::max(bytes, std::size_t{1});
    const std::size_t overhead = sizeof(allocation_header) + alignment - 1;
    if (payload <= std::numeric_limits<std::size_t>::max() - overhead) {
        // NOLINTNEXTLINE(cppcoreguidelines-avoid-malloc): Count C++ allocations in this test executable.
        if (void* block = std::malloc(payload + overhead)) {
            void* memory = static_cast<std::byte*>(block) + sizeof(allocation_header);
            std::size_t space = payload + alignment - 1;
            std::align(alignment, payload, memory, space);
            const allocation_header header{block, bytes};
            std::memcpy(static_cast<std::byte*>(memory) - sizeof(header), &header, sizeof(header));
            ++live;
            live_size += static_cast<std::ptrdiff_t>(bytes);
            peak_size = std::max(peak_size, live_size);
            return memory;
        }
    }
    throw std::bad_alloc();
}

void deallocate(void* memory) noexcept {
    if (!memory)
        return;
    allocation_header header{};
    std::memcpy(&header, static_cast<std::byte*>(memory) - sizeof(header), sizeof(header));
    --live;
    live_size -= static_cast<std::ptrdiff_t>(header.bytes);
    // NOLINTNEXTLINE(cppcoreguidelines-avoid-malloc): Match this test executable's allocation.
    std::free(header.block);
}
} // namespace

std::size_t khaoz::test::scalar_allocations() noexcept { return allocations; }

std::ptrdiff_t khaoz::test::live_allocations() noexcept { return live; }

void khaoz::test::fail_allocation_after(std::size_t count) noexcept { left_before_failure = count; }

bool khaoz::test::allocation_failure_pending() noexcept { return left_before_failure.has_value(); }

void khaoz::test::cancel_allocation_failure() noexcept { left_before_failure.reset(); }

khaoz::test::byte_watch::byte_watch() noexcept : start_(live_size) { peak_size = live_size; }

std::size_t khaoz::test::byte_watch::peak() const noexcept { return static_cast<std::size_t>(peak_size - start_); }

void* operator new(std::size_t bytes) {
    ++allocations;
    return allocate(bytes, std::align_val_t{__STDCPP_DEFAULT_NEW_ALIGNMENT__});
}

// The polymorphic default resource uses aligned new for arena blocks on some standard libraries.
void* operator new(std::size_t bytes, std::align_val_t alignment) { return allocate(bytes, alignment); }

// A stable sort takes its buffer this way. The address sanitizer has a form of its own, which no delete here matches.
void* operator new(std::size_t bytes, const std::nothrow_t&) noexcept {
    try {
        return ::operator new(bytes);
    } catch (const std::bad_alloc&) {
        return nullptr;
    }
}

void operator delete(void* memory) noexcept { deallocate(memory); }

void operator delete(void* memory, std::size_t) noexcept { deallocate(memory); }

void operator delete(void* memory, const std::nothrow_t&) noexcept { deallocate(memory); }

void operator delete(void* memory, std::align_val_t) noexcept { deallocate(memory); }

void operator delete(void* memory, std::size_t, std::align_val_t) noexcept { deallocate(memory); }
