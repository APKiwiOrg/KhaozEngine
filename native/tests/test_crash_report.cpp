#include <doctest/doctest.h>

#include <cstddef>
#include <cstdio>
#include <cstdlib>
#include <cstring>

namespace {
volatile std::size_t requested = 72;
volatile bool released = false;

// Each function does some work after its heap call, so that it stays on the stack during the call.
__declspec(noinline) char* take_damaged_block() {
    auto* block = static_cast<char*>(std::malloc(requested));
    if (block)
        block[0] = 1;
    return block;
}

__declspec(noinline) void release_damaged_block(char* block) {
    std::free(block);
    released = true;
}
} // namespace

TEST_SUITE("crash-report") {
    // scripts/windows-page-heap.ps1 runs this and looks for the block in the crash report.
    TEST_CASE("DamagesItsOwnHeap" * doctest::skip()) {
        char* block = take_damaged_block();
        REQUIRE(block != nullptr);
        std::printf("block=%p\n", static_cast<void*>(block));
        std::fflush(stdout);
        std::memset(block, 1, requested + 4);
        release_damaged_block(block);
    }
}
