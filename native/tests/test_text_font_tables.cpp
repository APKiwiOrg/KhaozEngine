#include "render/text/font_refusal.hpp"
#include "render/text/font_tables.hpp"
#include "text_test_font.hpp"

#include <doctest/doctest.h>

#include <cstddef>
#include <cstdint>
#include <utility>

namespace {

using namespace khaoz::test::text;
namespace text = khaoz::render::text;

void rejects(const font_file& font, const char* bad_table) {
    try {
        text::check_tables(font.write());
        FAIL_CHECK("Accepted a malformed table");
    } catch (const text::refused& failure) {
        CHECK(failure.reason == KHAOZ_TEXT_REASON_FONT_TABLE);
        CHECK(failure.table == tag(bad_table));
    }
}

size_t character_segments(font_file& font) {
    const auto& map = font["cmap"];
    return u32(map, 4 + (size_t{u16(map, 2)} - 1) * 8 + 4);
}

size_t glyph_location(font_file& font, char32_t code) {
    const size_t index = font.letter(code);
    const bytes& offsets = font["loca"];
    return u16(font["head"], 50) == 0 ? size_t{u16(offsets, index * 2)} * 2 : u32(offsets, index * 4);
}

struct glyph_component {
    char32_t base;
    char32_t child;
};

void composite(font_file& font, glyph_component component) {
    const auto [base, child] = component;
    auto& outlines = font["glyf"];
    const size_t at = glyph_location(font, base);
    put16(outlines, at, 0xffff);
    put16(outlines, at + 10, 2);
    put16(outlines, at + 12, font.letter(child));
    put16(outlines, at + 14, 0);
}

} // namespace

TEST_SUITE("TextFont") {
    TEST_CASE("The segment directory and glyph indices fit the declared character subtable") {
        auto font = font_file::read(shipped_file());
        auto& map = font["cmap"];
        const size_t header = character_segments(font);
        REQUIRE(u16(map, header) == 4);
        SUBCASE("Segment count exceeds the subtable") { put16(map, header + 6, 0xfffe); }
        SUBCASE("Search width does not match the segment count") { put16(map, header + 8, 0xfffe); }
        SUBCASE("Search shift does not match the segment count") { put16(map, header + 12, 0xfffe); }
        SUBCASE("Glyph offset goes beyond the subtable") {
            const size_t segments = u16(map, header + 6);
            put16(map, header + 16 + 3 * segments, 0xfffe);
        }
        rejects(font, "cmap");
    }

    TEST_CASE("Trimmed and grouped character maps fit their declared count") {
        for (const auto& [format, count] : {std::pair{6U, 65535U}, {12U, 1000U}, {12U, 0x40000000U}, {13U, 1U}}) {
            CAPTURE(format);
            CAPTURE(count);
            auto font = font_file::read(shipped_file());
            const uint32_t length = format == 6 ? 12 : 16;
            bytes map(12 + length);
            put16(map, 2, 1);
            put16(map, 4, 3);
            put16(map, 6, 10);
            put32(map, 8, 12);
            put16(map, 12, format);
            if (format == 6) {
                put16(map, 14, length);
                put16(map, 20, count);
            } else {
                put32(map, 16, length);
                put32(map, 24, count);
            }
            font["cmap"] = std::move(map);
            rejects(font, "cmap");
        }
    }

    TEST_CASE("Contour endpoints, instructions and coordinates fit one glyph") {
        auto font = font_file::read(shipped_file());
        auto& outlines = font["glyf"];
        const size_t at = glyph_location(font, U'A');
        const size_t contours = u16(outlines, at);
        REQUIRE(contours > 1);
        SUBCASE("End point list exceeds the glyph") { put16(outlines, at, 30000); }
        SUBCASE("Last point cannot fit") { put16(outlines, at + 8 + 2 * contours, 0xffff); }
        SUBCASE("Contour endpoints repeat") { put16(outlines, at + 12, u16(outlines, at + 10)); }
        SUBCASE("Instructions reach beyond the glyph") { put16(outlines, at + 10 + 2 * contours, 0xffff); }
        SUBCASE("The last glyph does not contain its own header") {
            auto& offsets = font["loca"];
            const size_t glyphs = u16(font["maxp"], 4);
            const bool wide = u16(font["head"], 50) != 0;
            offsets.assign((glyphs + 1) * (wide ? 4 : 2), 0);
            if (wide)
                put32(offsets, glyphs * 4, 2);
            else
                put16(offsets, glyphs * 2, 1);
            outlines.resize(2);
        }
        rejects(font, "glyf");
    }

    TEST_CASE("A composite graph only admits acyclic glyphs within its declared depth") {
        auto font = font_file::read(shipped_file());
        SUBCASE("Self reference") { composite(font, {.base = U'A', .child = U'A'}); }
        SUBCASE("Mutual reference") {
            composite(font, {.base = U'A', .child = U'e'});
            composite(font, {.base = U'e', .child = U'A'});
        }
        SUBCASE("Chain deeper than maxp") {
            put16(font["maxp"], 30, 1);
            composite(font, {.base = U'A', .child = U'e'});
            composite(font, {.base = U'e', .child = U'S'});
        }
        SUBCASE("Chain deeper than the engine limit") {
            put16(font["maxp"], 30, 9);
            constexpr auto chain = U"ABCDEFGHJS";
            for (size_t at = 0; at < 9; ++at)
                composite(font, {.base = chain[at], .child = chain[at + 1]});
        }
        rejects(font, "glyf");
    }

    TEST_CASE("Any negative number of contours marks a composite glyph") {
        for (const uint32_t contours : {0xffffU, 0xfffeU, 0x8000U}) {
            CAPTURE(contours);
            auto font = font_file::read(shipped_file());
            put16(font["maxp"], 30, 4);
            composite(font, {.base = U'A', .child = U'e'});
            put16(font["glyf"], glyph_location(font, U'A'), contours);
            const open_font opened{font.write()};
            CHECK(opened.token() != 0);
        }
    }

    TEST_CASE("Position and kerning tables contain their headers and the lookup directory") {
        auto font = font_file::read(shipped_file());
        SUBCASE("GPOS is present but empty") {
            font["GPOS"].clear();
            rejects(font, "GPOS");
        }
        SUBCASE("GPOS only contains its header") {
            font["GPOS"].resize(10);
            rejects(font, "GPOS");
        }
        SUBCASE("GPOS lookup directory starts outside its table") {
            put16(font["GPOS"], 8, 0xffff);
            rejects(font, "GPOS");
        }
        SUBCASE("kern is present but empty") {
            font.remove("GPOS");
            font.remove("kern");
            font.tables.push_back({"kern", {}});
            rejects(font, "kern");
        }
    }
}
