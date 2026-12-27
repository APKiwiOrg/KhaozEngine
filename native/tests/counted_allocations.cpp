#include "counted_allocations.hpp"

#include <cstddef>
#include <cstdlib>
#include <new>
#include <optional>

// They have a file of their own because GCC warns about a mismatched free where it inlines only the delete:
// https://gcc.gnu.org/bugzilla/show_bug.cgi?id=103993

namespace {
thread_local std::size_t allocations = 0;
thread_local std::ptrdiff_t live = 0;
thread_local std::optional<std::size_t> left_before_failure;
} // namespace

std::size_t khaoz::test::scalar_allocations() noexcept { return allocations; }

std::ptrdiff_t khaoz::test::live_allocations() noexcept { return live; }

void khaoz::test::fail_allocation_after(std::size_t count) noexcept { left_before_failure = count; }

bool khaoz::test::allocation_failure_pending() noexcept { return left_before_failure.has_value(); }

void khaoz::test::cancel_allocation_failure() noexcept { left_before_failure.reset(); }

void* operator new(std::size_t bytes) {
    ++allocations;
    if (left_before_failure && (*left_before_failure)-- == 0) {
        left_before_failure.reset();
        throw std::bad_alloc();
    }
    // NOLINTNEXTLINE(cppcoreguidelines-avoid-malloc): Count C++ allocations in this test executable.
    if (void* memory = std::malloc(bytes == 0 ? 1 : bytes)) {
        ++live;
        return memory;
    }
    throw std::bad_alloc();
}

// A stable sort takes its buffer this way. The address sanitizer has a form of its own, which no delete here matches.
void* operator new(std::size_t bytes, const std::nothrow_t&) noexcept {
    try {
        return ::operator new(bytes);
    } catch (const std::bad_alloc&) {
        return nullptr;
    }
}

void operator delete(void* memory) noexcept {
    if (memory)
        --live;
    // NOLINTNEXTLINE(cppcoreguidelines-avoid-malloc): Match this test executable's scalar allocation.
    std::free(memory);
}

void operator delete(void* memory, std::size_t) noexcept { ::operator delete(memory); }

void operator delete(void* memory, const std::nothrow_t&) noexcept { ::operator delete(memory); }
