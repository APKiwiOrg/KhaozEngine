#include "counted_allocations.hpp"

#include <cstddef>
#include <cstdlib>
#include <new>

// They have a file of their own because GCC warns about a mismatched free where it inlines only the delete:
// https://gcc.gnu.org/bugzilla/show_bug.cgi?id=103993

namespace {
thread_local std::size_t allocations = 0;
} // namespace

std::size_t khaoz::test::scalar_allocations() noexcept { return allocations; }

void* operator new(std::size_t bytes) {
    ++allocations;
    // NOLINTNEXTLINE(cppcoreguidelines-avoid-malloc): Count C++ allocations in this test executable.
    if (void* memory = std::malloc(bytes == 0 ? 1 : bytes))
        return memory;
    throw std::bad_alloc();
}

void operator delete(void* memory) noexcept {
    // NOLINTNEXTLINE(cppcoreguidelines-avoid-malloc): Match this test executable's scalar allocation.
    std::free(memory);
}

void operator delete(void* memory, std::size_t) noexcept { ::operator delete(memory); }
