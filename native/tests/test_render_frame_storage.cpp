#include "gpu_test_device.hpp"
#include "khaoz/khaoz_render.h"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdlib>
#include <new>

namespace {

thread_local bool watch_allocations{};
thread_local bool tracking_overflow{};
thread_local std::array<void*, 32> allocations{};

struct packet_fixture {
    khaoz_render_packet_header header{KHAOZ_RENDER_PACKET_VERSION, sizeof(header), sizeof(packet_fixture), 3};
    std::array<khaoz_render_packet_block, 3> blocks{{
        {KHAOZ_RENDER_BLOCK_FRAME_VIEW, offsetof(packet_fixture, view), sizeof(khaoz_render_frame_view), 1,
         sizeof(khaoz_render_frame_view), 0},
        {KHAOZ_RENDER_BLOCK_RIGID_INSTANCES, offsetof(packet_fixture, rigid), sizeof(khaoz_render_rigid_instance), 1,
         sizeof(khaoz_render_rigid_instance), 0},
        {KHAOZ_RENDER_BLOCK_DISPLAY_LINES, offsetof(packet_fixture, lines), 2 * sizeof(khaoz_render_line_vertex), 2,
         sizeof(khaoz_render_line_vertex), 0},
    }};
    khaoz_render_frame_view view{};
    khaoz_render_rigid_instance rigid{};
    std::array<khaoz_render_line_vertex, 2> lines{};
};

} // namespace

void* operator new(std::size_t size) {
    // NOLINTNEXTLINE(cppcoreguidelines-avoid-malloc): Observe native prepare allocations in this test executable.
    auto* memory = std::malloc(size == 0 ? 1 : size);
    if (memory == nullptr)
        throw std::bad_alloc{};
    if (watch_allocations) {
        auto free_slot = std::ranges::find(allocations, nullptr);
        if (free_slot == allocations.end())
            tracking_overflow = true;
        else
            *free_slot = memory;
    }
    return memory;
}

void operator delete(void* memory) noexcept {
    if (auto found = std::ranges::find(allocations, memory); found != allocations.end())
        *found = nullptr;
    // NOLINTNEXTLINE(cppcoreguidelines-avoid-malloc): Match this executable's replacement allocation.
    std::free(memory);
}

void operator delete(void* memory, std::size_t) noexcept { ::operator delete(memory); }

TEST_CASE("DestroyReleasesPreparedFrameAllocations") {
    using khaoz::gpu::test::ok;
    khaoz::gpu::test::headless device;
    const khaoz_render_renderer_desc desc{sizeof(desc),
                                          KHAOZ_RENDER_DESCRIPTOR_VERSION,
                                          device.id,
                                          KHAOZ_GPU_BACKEND_VULKAN,
                                          1,
                                          {KHAOZ_GPU_FORMAT_RGBA8_UNORM},
                                          KHAOZ_RENDER_NO_DEPTH,
                                          1};
    khaoz_renderer_token renderer{};
    ok(khaoz_render_renderer_create(&desc, &renderer, nullptr));
    const packet_fixture packet;
    khaoz_render_prepare_results results{};
    watch_allocations = true;
    const auto prepared = khaoz_render_prepare(renderer, &packet, sizeof(packet), &results, nullptr);
    watch_allocations = false;
    const auto allocated = std::ranges::count_if(allocations, [](auto* memory) { return memory != nullptr; });

    ok(khaoz_render_renderer_destroy(renderer, nullptr));

    CHECK(prepared == KHAOZ_OK);
    CHECK_FALSE(tracking_overflow);
    CHECK(allocated > 0);
    CHECK(std::ranges::all_of(allocations, [](auto* memory) { return memory == nullptr; }));
}
