#include "gpu/uniform_slots.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bitset>

TEST_SUITE("GpuUniformSlots") {
    TEST_CASE("UniformSlotsReportEveryRangeThatSharesASlot") {
        constexpr uint32_t slots = 200;
        constexpr uint32_t slot_bytes = 256;
        struct byte_range {
            uint32_t begin;
            uint32_t end;
        };
        uint32_t state = 1;
        const auto below = [&](uint32_t limit) {
            state = state * 1'103'515'245u + 12'345u;
            return (state >> 8u) % limit;
        };
        const auto next_range = [&] {
            const auto begin = below(slots * slot_bytes);
            const auto length = below(3) == 0 ? slots * slot_bytes : 3 * slot_bytes;
            return byte_range{begin, std::min(slots * slot_bytes, begin + 1 + below(length))};
        };
        const auto touched = [](byte_range range) {
            std::bitset<slots> result;
            for (auto slot = range.begin / slot_bytes; slot <= (range.end - 1) / slot_bytes; ++slot)
                result.set(slot);
            return result;
        };
        const std::array<int, 2> buffers{};
        for (int round = 0; round < 100; ++round) {
            khaoz::gpu::uniform_slots marked;
            std::array<std::bitset<slots>, 2> expected;
            for (int step = 0; step < 12; ++step) {
                const auto target = below(2);
                const auto used = next_range();
                marked.mark(&buffers.at(target), used.begin, used.end);
                expected.at(target) |= touched(used);
                for (size_t index = 0; index < buffers.size(); ++index) {
                    const auto probe = next_range();
                    REQUIRE(marked.any(&buffers.at(index), probe.begin, probe.end) ==
                            (expected.at(index) & touched(probe)).any());
                }
            }
        }
    }
}
