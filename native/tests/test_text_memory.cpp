#include "counted_allocations.hpp"
#include "render/text/call_memory.hpp"
#include "render/text/font_refusal.hpp"
#include "text_test_font.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <vector>

namespace {

using namespace khaoz::test;
using namespace khaoz::test::text;

} // namespace

TEST_SUITE("TextMemory") {
    TEST_CASE("Memory that runs out while a font opens leaves no token and no bytes") {
        const bytes shipped = shipped_file();
        khaoz_text_refusal refusal{};
        khaoz_text_font_token token = 0;
        REQUIRE(open(shipped, token, refusal) == KHAOZ_OK);
        REQUIRE(khaoz_text_font_destroy(token, &refusal) == KHAOZ_OK);

        // A thread keeps the text of its last error, on Windows in counted memory, so one refused call makes that room.
        fail_allocation_after(0);
        const khaoz_status refused = open(shipped, token, refusal);
        cancel_allocation_failure();
        REQUIRE(refused == KHAOZ_ERROR_OUT_OF_MEMORY);

        size_t failures = 0;
        for (;; ++failures) {
            REQUIRE(failures < 100);
            const auto live = live_bytes();
            token = 1;
            fail_allocation_after(failures);
            const khaoz_status status = open(shipped, token, refusal);
            const bool unused = allocation_failure_pending();
            cancel_allocation_failure();
            if (unused) {
                REQUIRE(status == KHAOZ_OK);
                break;
            }
            CHECK(status == KHAOZ_ERROR_OUT_OF_MEMORY);
            CHECK(refusal.reason == KHAOZ_TEXT_REASON_ALLOCATION);
            CHECK(token == 0);
            CHECK(live_bytes() == live);
        }
        CHECK(failures >= 3);
        CHECK(khaoz_text_font_destroy(token, &refusal) == KHAOZ_OK);
    }

    TEST_CASE("Measuring and breaking allocate nothing") {
        const open_font font{shipped_file()};
        constexpr std::array<uint16_t, 12> text{'A', 'V', ' ', ' ', 'T', 'o', '1', '7', '\n', 'W', 'o', 0x6f22};
        constexpr khaoz_text_style style{14, 0.5F, 0, KHAOZ_TEXT_EQUAL_FIGURES};
        khaoz_text_break_desc desc{sizeof(desc),
                                   KHAOZ_TEXT_DESCRIPTOR_VERSION,
                                   style,
                                   20,
                                   KHAOZ_TEXT_ALIGN_CENTER,
                                   KHAOZ_TEXT_BREAK_ELLIPSIS,
                                   0,
                                   static_cast<uint32_t>(text.size()),
                                   0,
                                   text.data()};
        std::array<khaoz_text_line, 4> lines{};
        khaoz_text_break_result result{};
        khaoz_text_metrics metrics{};
        float width = 0;
        const auto before = scalar_allocations();
        CHECK(khaoz_text_measure(font.token(), &style, text.data(), static_cast<uint32_t>(text.size()), &width,
                                 nullptr) == KHAOZ_OK);
        CHECK(khaoz_text_break(font.token(), &desc, lines.data(), static_cast<uint32_t>(lines.size()), &result,
                               nullptr) == KHAOZ_OK);
        CHECK(khaoz_text_font_metrics(font.token(), 14, &metrics, nullptr) == KHAOZ_OK);
        CHECK(scalar_allocations() == before);
        CHECK(result.line_count == 3);
    }

    TEST_CASE("The memory of a call goes back when an assertion ends the call") {
        const auto live = live_bytes();
        try {
            khaoz::render::text::call_memory memory;
            constexpr std::array<size_t, 5> sizes{1, 24, 70000, 3, 65536};
            std::array<void*, sizes.size()> blocks{};
            for (size_t index = 0; index < sizes.size(); ++index) {
                blocks[index] = memory.allocate(sizes[index]);
                CHECK(std::bit_cast<uintptr_t>(blocks[index]) % alignof(std::max_align_t) == 0);
                std::memset(blocks[index], static_cast<int>(index + 1), sizes[index]);
            }
            for (size_t index = 0; index < sizes.size(); ++index) {
                std::vector<uint8_t> kept(sizes[index]);
                std::memcpy(kept.data(), blocks[index], sizes[index]);
                CHECK(std::ranges::all_of(kept, [&](uint8_t value) { return value == index + 1; }));
            }
            CHECK(live_bytes() > live);
            khaoz::render::text::assertion_failed();
            FAIL("The assertion returned");
        } catch (const khaoz::render::text::refused& error) {
            CHECK(error.reason == KHAOZ_TEXT_REASON_FONT_DATA);
        }
        CHECK(live_bytes() == live);
    }
}
