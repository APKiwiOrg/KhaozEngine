#include "counted_allocations.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdlib>
#include <cstring>
#include <limits>
#include <new>
#include <optional>
#include <utility>

#if defined(__SANITIZE_ADDRESS__)
#define KHAOZ_TEST_ADDRESS_SANITIZER
#elif defined(__has_feature)
#if __has_feature(address_sanitizer)
#define KHAOZ_TEST_ADDRESS_SANITIZER
#endif
#endif
#if defined(KHAOZ_TEST_ADDRESS_SANITIZER) && __has_include(<sanitizer/asan_interface.h>)
#include <sanitizer/asan_interface.h>
#else
#define ASAN_POISON_MEMORY_REGION(address, size) static_cast<void>(0)
#define ASAN_UNPOISON_MEMORY_REGION(address, size) static_cast<void>(0)
#endif

// They have a file of their own because GCC warns about a mismatched free where it inlines only the delete:
// https://gcc.gnu.org/bugzilla/show_bug.cgi?id=103993

namespace {
thread_local std::size_t allocations = 0;
thread_local std::ptrdiff_t live = 0;
thread_local std::ptrdiff_t bytes_live = 0;
thread_local std::ptrdiff_t bytes_peak = 0;
thread_local std::optional<std::size_t> left_before_failure;
thread_local void (*allocation_callback)(void*) = nullptr;
thread_local void* allocation_context = nullptr;
thread_local void (*watch_callback)(void*) = nullptr;
thread_local void* watch_context = nullptr;

// The size asked for stands before its block, in a space that keeps the alignment that operator new promises.
constexpr std::size_t size_space = 16;
static_assert(__STDCPP_DEFAULT_NEW_ALIGNMENT__ <= size_space && alignof(std::max_align_t) <= size_space);

std::ptrdiff_t counted_bytes(std::size_t bytes) noexcept {
#ifdef _MSVC_STL_VERSION
    // MSVC STL adds 39 bytes to align allocations of 4096 bytes or more to 32 bytes.
    constexpr std::size_t alignment_overhead = 39;
    if (bytes >= 4096 + alignment_overhead)
        bytes -= alignment_overhead;
#endif
    return static_cast<std::ptrdiff_t>(bytes);
}
} // namespace

std::size_t khaoz::test::scalar_allocations() noexcept { return allocations; }

std::ptrdiff_t khaoz::test::live_allocations() noexcept { return live; }

std::ptrdiff_t khaoz::test::live_bytes() noexcept { return bytes_live; }

std::ptrdiff_t khaoz::test::peak_bytes() noexcept { return bytes_peak; }

void khaoz::test::reset_peak_bytes() noexcept { bytes_peak = bytes_live; }

void khaoz::test::fail_allocation_after(std::size_t count) noexcept { left_before_failure = count; }

bool khaoz::test::allocation_failure_pending() noexcept { return left_before_failure.has_value(); }

void khaoz::test::cancel_allocation_failure() noexcept { left_before_failure.reset(); }

void khaoz::test::on_next_allocation(void (*callback)(void*), void* context) noexcept {
    allocation_callback = callback;
    allocation_context = context;
}

void khaoz::test::after_each_allocation(void (*callback)(void*), void* context) noexcept {
    watch_callback = callback;
    watch_context = context;
}

void* operator new(std::size_t bytes) {
    if (const auto callback = std::exchange(allocation_callback, nullptr))
        callback(allocation_context);
    ++allocations;
    if (left_before_failure && (*left_before_failure)-- == 0) {
        left_before_failure.reset();
        throw std::bad_alloc();
    }
    if (bytes > std::numeric_limits<std::size_t>::max() - size_space)
        throw std::bad_alloc();
    // NOLINTNEXTLINE(cppcoreguidelines-avoid-malloc): Count C++ allocations in this test executable.
    if (void* memory = std::malloc(size_space + bytes)) {
        std::memcpy(memory, &bytes, sizeof(bytes));
        // Poisoned, so that the address sanitizer still finds a write before the block.
        ASAN_POISON_MEMORY_REGION(memory, size_space);
        ++live;
        bytes_live += counted_bytes(bytes);
        bytes_peak = std::max(bytes_peak, bytes_live);
        if (watch_callback != nullptr)
            watch_callback(watch_context);
        return static_cast<std::byte*>(memory) + size_space;
    }
    throw std::bad_alloc();
}

// Route nothrow allocations through the same header as delete, including under the address sanitizer.
void* operator new(std::size_t bytes, const std::nothrow_t&) noexcept {
    try {
        return ::operator new(bytes);
    } catch (const std::bad_alloc&) {
        return nullptr;
    }
}

void operator delete(void* memory) noexcept {
    if (!memory)
        return;
    void* const block = static_cast<std::byte*>(memory) - size_space;
    ASAN_UNPOISON_MEMORY_REGION(block, size_space);
    std::size_t bytes = 0;
    std::memcpy(&bytes, block, sizeof(bytes));
    --live;
    bytes_live -= counted_bytes(bytes);
    // NOLINTNEXTLINE(cppcoreguidelines-avoid-malloc): Match this test executable's scalar allocation.
    std::free(block);
}

void operator delete(void* memory, std::size_t) noexcept { ::operator delete(memory); }

void operator delete(void* memory, const std::nothrow_t&) noexcept { ::operator delete(memory); }

// The address sanitizer brings array forms of its own that never call the scalar ones.
void* operator new[](std::size_t bytes) { return ::operator new(bytes); }

void* operator new[](std::size_t bytes, const std::nothrow_t& tag) noexcept { return ::operator new(bytes, tag); }

void operator delete[](void* memory) noexcept { ::operator delete(memory); }

void operator delete[](void* memory, std::size_t) noexcept { ::operator delete(memory); }

void operator delete[](void* memory, const std::nothrow_t&) noexcept { ::operator delete(memory); }
