#include "render/text/pen.hpp"
#include "text_test_font.hpp"

#include <doctest/doctest.h>

#include <array>
#include <atomic>
#include <latch>
#include <limits>
#include <thread>

namespace {

using namespace khaoz::test::text;
using namespace std::string_view_literals;

constexpr khaoz_text_style plain{16, 0, 0, KHAOZ_TEXT_NO_KERNING};
constexpr khaoz_text_style kerned{16, 0, 0, 0};

khaoz_text_refusal refusal_of(const bytes& file) {
    khaoz_text_font_token token = 1;
    khaoz_text_refusal refusal{};
    CHECK(open(file, token, refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(token == 0);
    return refusal;
}

// The place of a glyph in a coverage table, or -1.
int coverage(const bytes& data, size_t at, uint32_t glyph) {
    const uint32_t count = u16(data, at + 2);
    for (size_t index = 0; index < count; ++index) {
        if (u16(data, at) == 1) {
            if (u16(data, at + 4 + index * 2) == glyph)
                return static_cast<int>(index);
            continue;
        }
        const size_t range = at + 4 + index * 6;
        if (glyph >= u16(data, range) && glyph <= u16(data, range + 2))
            return static_cast<int>(u16(data, range + 4) + glyph - u16(data, range));
    }
    return -1;
}

uint32_t glyph_class(const bytes& data, size_t at, uint32_t glyph) {
    if (u16(data, at) == 1) {
        const uint32_t first = u16(data, at + 2);
        return glyph >= first && glyph < first + u16(data, at + 4) ? u16(data, at + 6 + size_t{2} * (glyph - first))
                                                                   : 0;
    }
    for (size_t index = 0; index < u16(data, at + 2); ++index) {
        const size_t range = at + 4 + index * 6;
        if (glyph >= u16(data, range) && glyph <= u16(data, range + 2))
            return u16(data, range + 4);
    }
    return 0;
}

// The pair value of the shipped font, whose pair lookup has one subtable of pairs and one of classes.
int pair_value(const bytes& data, uint32_t left, uint32_t right) {
    const size_t lookups = u16(data, 8);
    for (size_t index = 0; index < u16(data, lookups); ++index) {
        const size_t lookup = lookups + u16(data, lookups + 2 + index * 2);
        if (u16(data, lookup) != 2)
            continue;
        for (size_t part = 0; part < u16(data, lookup + 4); ++part) {
            const size_t table = lookup + u16(data, lookup + 6 + part * 2);
            REQUIRE(u16(data, table + 4) == 4);
            REQUIRE(u16(data, table + 6) == 0);
            const int covered = coverage(data, table + u16(data, table + 2), left);
            if (covered < 0)
                continue;
            if (u16(data, table) == 2) {
                const size_t row = glyph_class(data, table + u16(data, table + 8), left);
                const size_t column = glyph_class(data, table + u16(data, table + 10), right);
                return i16(data, table + 16 + (row * u16(data, table + 14) + column) * 2);
            }
            const size_t pairs = table + u16(data, table + 10 + static_cast<size_t>(covered) * 2);
            for (size_t pair = 0; pair < u16(data, pairs); ++pair) {
                if (u16(data, pairs + 2 + pair * 4) == right)
                    return i16(data, pairs + 4 + pair * 4);
            }
        }
    }
    return 0;
}

// The old table for a font without GPOS.
bytes kern_table(font_file& file, std::vector<std::pair<std::u16string_view, int>> pairs) {
    const auto key = [&](std::u16string_view pair) { return file.letter(pair[0]) << 16U | file.letter(pair[1]); };
    std::ranges::sort(pairs, {}, [&](const auto& pair) { return key(pair.first); });
    bytes table(18 + pairs.size() * 6);
    put16(table, 2, 1);
    put16(table, 6, static_cast<uint32_t>(table.size() - 4));
    put16(table, 8, 1);
    put16(table, 10, static_cast<uint32_t>(pairs.size()));
    for (size_t index = 0; index < pairs.size(); ++index) {
        put32(table, 18 + index * 6, key(pairs[index].first));
        put16(table, 22 + index * 6, static_cast<uint32_t>(pairs[index].second));
    }
    return table;
}

// The shipped figures share one width, so the test makes one narrow and gives figures pairs of their own.
bytes uneven_figures() {
    font_file file = font_file::read(shipped_file());
    put16(file["hmtx"], file.advance_offset(U'1'), 500);
    file.remove("GPOS");
    file.tables.push_back({"kern", kern_table(file, {{u"17", -200}, {u"T1", -300}, {u"To", -100}})});
    return file.write();
}

} // namespace

TEST_SUITE("TextFont") {
    TEST_CASE("Metrics are the line numbers of the font at the size of its em") {
        font_file file = font_file::read(shipped_file());
        bytes& lines = file["hhea"];
        put16(lines, 8, 120);
        const open_font font{file.write()};
        for (const float size : {14.0F, 20.5F}) {
            khaoz_text_metrics metrics{};
            khaoz_text_refusal refusal{};
            REQUIRE(khaoz_text_font_metrics(font.token(), size, &metrics, &refusal) == KHAOZ_OK);
            CHECK(metrics.ascent == doctest::Approx(i16(lines, 4) * file.scale(size)));
            CHECK(metrics.descent == doctest::Approx(-i16(lines, 6) * file.scale(size)));
            CHECK(metrics.line_height == doctest::Approx(metrics.ascent + metrics.descent + 120 * file.scale(size)));
        }
    }

    TEST_CASE("A character takes the room of its letter, of a question mark or none") {
        const bytes shipped = shipped_file();
        font_file file = font_file::read(shipped);
        const open_font font{shipped};
        const double scale = file.scale(plain.size);
        for (const char32_t code : {U' ', U'W', U'i', U'\u00f6', U'\u00df', U'\u0142', U'\u0416', U'\u03a9'}) {
            CAPTURE(static_cast<uint32_t>(code));
            REQUIRE(file.letter(code) != 0);
            CHECK(font.measure(std::u16string(1, static_cast<char16_t>(code)), plain) ==
                  doctest::Approx(file.advance(code) * scale));
        }
        const float missing = font.measure(u"?", plain);
        CHECK(missing > 0);
        const std::u16string first_half(1, char16_t{0xd83d});
        const std::u16string second_half(1, char16_t{0xde00});
        CHECK(font.measure(u"\u6f22", plain) == missing);
        CHECK(font.measure(first_half + second_half, plain) == missing);
        CHECK(font.measure(first_half, plain) == missing);
        CHECK(font.measure(second_half + first_half, plain) == doctest::Approx(2 * missing));
        CHECK(font.measure(u"\t\n\r\0\x7f\x85"sv, plain) == 0);
        CHECK(font.measure(u"", plain) == 0);
    }

    TEST_CASE("Kerning moves the second letter by the pair value of the font") {
        const bytes shipped = shipped_file();
        font_file file = font_file::read(shipped);
        const open_font font{shipped};
        const std::u16string_view letters = u"AFLPTVWYaeforvwy\u00d6\u00f6.,-\u2019";
        size_t moved = 0;
        for (const char16_t left : letters) {
            for (const char16_t right : letters) {
                const int value = pair_value(file["GPOS"], file.letter(left), file.letter(right));
                moved += value != 0 ? 1 : 0;
                CAPTURE(static_cast<uint32_t>(left));
                CAPTURE(static_cast<uint32_t>(right));
                const std::u16string pair{left, right};
                const double shift = double{font.measure(pair, kerned)} - font.measure(pair, plain);
                CHECK(shift == doctest::Approx(value * file.scale(kerned.size)));
            }
        }
        CHECK(moved > 100);

        file.remove("GPOS");
        file.tables.push_back({"kern", kern_table(file, {{u"AV", -150}, {u"To", -220}, {u"LT", 90}})});
        const open_font old{file.write()};
        for (const auto& [pair, value] : {std::pair{u"AV", -150}, {u"To", -220}, {u"LT", 90}, {u"VA", 0}}) {
            const double shift = double{old.measure(pair, kerned)} - old.measure(pair, plain);
            CHECK(shift == doctest::Approx(value * file.scale(kerned.size)));
        }
    }

    TEST_CASE("Spacing stands between two letters and nowhere else") {
        const open_font font{shipped_file()};
        const auto added = [&](std::u16string_view text, float spacing) {
            khaoz_text_style style = kerned;
            style.spacing = spacing;
            return font.measure(text, style) - font.measure(text, kerned);
        };
        CHECK(added(u"", 3) == 0);
        CHECK(added(u"a", 3) == 0);
        CHECK(added(u"abc", 3) == doctest::Approx(6));
        CHECK(added(u"a\tb", 3) == doctest::Approx(3));
        CHECK(added(u"a b", -1.5F) == doctest::Approx(-3));
    }

    TEST_CASE("Equal figures share the widest advance, stand in its middle and do not kern") {
        const bytes shipped = uneven_figures();
        font_file file = font_file::read(shipped);
        const open_font font{shipped};
        const double scale = file.scale(kerned.size);
        const double widest = file.advance(U'0') * scale;
        khaoz_text_style equal = kerned;
        equal.flags = KHAOZ_TEXT_EQUAL_FIGURES;
        CHECK(font.measure(u"17", kerned) == doctest::Approx((500 + file.advance(U'7') - 200) * scale));
        CHECK(font.measure(u"17", equal) == doctest::Approx(2 * widest));
        CHECK(font.measure(u"1111111111", equal) == doctest::Approx(font.measure(u"0123456789", equal)));
        CHECK(font.measure(u"T1", equal) == doctest::Approx(file.advance(U'T') * scale + widest));
        CHECK(font.measure(u"To", equal) == font.measure(u"To", kerned));

        const khaoz::render::text::font face{shipped};
        khaoz::render::text::pen line{face, equal};
        line.place(U'0');
        const auto narrow = line.place(U'1');
        CHECK(narrow.shape.index == file.letter(U'1'));
        CHECK(narrow.x - widest == doctest::Approx((file.advance(U'0') - 500) * scale / 2));
    }

    TEST_CASE("A font that is cut off anywhere is refused with the table that it lost") {
        const bytes shipped = shipped_file();
        std::vector<size_t> ends{0, 1, 4, 11, 12};
        const size_t directory = 12 + size_t{16} * u16(shipped, 4);
        for (size_t entry = 12; entry < directory; entry += 16) {
            const size_t start = u32(shipped, entry + 8);
            const size_t length = u32(shipped, entry + 12);
            ends.insert(ends.end(), {entry + 7, start, start + 1, start + length / 2, start + length - 1});
        }
        for (size_t part = 1; part < 64; ++part)
            ends.push_back(shipped.size() * part / 64);
        for (const size_t end : ends) {
            CAPTURE(end);
            const auto refusal = refusal_of(bytes(shipped.begin(), shipped.begin() + static_cast<std::ptrdiff_t>(end)));
            CHECK(refusal.reason == (end < 12 ? KHAOZ_TEXT_REASON_FONT_FORMAT : KHAOZ_TEXT_REASON_FONT_TABLE));
            if (end < directory)
                continue;
            bool named = false;
            for (size_t entry = 12; entry < directory; entry += 16) {
                if (u32(shipped, entry) == refusal.table)
                    named = u32(shipped, entry + 8) + u32(shipped, entry + 12) > end;
            }
            CHECK(named);
        }
        const open_font whole{shipped};
    }

    TEST_CASE("A table that is missing or shorter than its counts say is refused by name") {
        const bytes shipped = shipped_file();
        for (const std::string_view name : {"head", "hhea", "maxp", "hmtx", "cmap", "loca", "glyf"}) {
            CAPTURE(name);
            font_file missing = font_file::read(shipped);
            missing.remove(name);
            CHECK(refusal_of(missing.write()).table == tag(name));
        }
        for (const auto& [name, size] : {std::pair<std::string_view, size_t>{"head", 53},
                                         {"hhea", 35},
                                         {"maxp", 5},
                                         {"hmtx", 5175},
                                         {"cmap", 1665},
                                         {"loca", 2589},
                                         {"glyf", 100000},
                                         {"GPOS", 9},
                                         {"kern", 29}}) {
            CAPTURE(name);
            font_file cut = font_file::read(shipped);
            if (name == "kern")
                cut.tables.push_back({"kern", kern_table(cut, {{u"AV", -150}, {u"To", -220}})});
            const open_font control{cut.write()};
            REQUIRE(cut[name].size() > size);
            cut[name].resize(size);
            const auto refusal = refusal_of(cut.write());
            CHECK(refusal.reason == KHAOZ_TEXT_REASON_FONT_TABLE);
            CHECK(refusal.table == tag(name));
        }
        font_file flat = font_file::read(shipped);
        put16(flat["hhea"], 4, u16(flat["hhea"], 6));
        CHECK(refusal_of(flat.write()).table == tag("hhea"));
        font_file no_size = font_file::read(shipped);
        put16(no_size["head"], 18, 0);
        CHECK(refusal_of(no_size.write()).table == tag("head"));
    }

    TEST_CASE("Data that the reader does not know ends the call and not the process") {
        font_file file = font_file::read(shipped_file());
        bytes& characters = file["cmap"];
        for (size_t index = 0; index < u16(characters, 2); ++index)
            put16(characters, u32(characters, 4 + index * 8 + 4), 2);
        CHECK(refusal_of(file.write()).reason == KHAOZ_TEXT_REASON_FONT_DATA);
    }

    TEST_CASE("Glyph bounds use em units and do not substitute for missing scalars") {
        const open_font font{shipped_file()};
        khaoz_text_glyph_bounds glyph{};
        khaoz_text_refusal refusal{};
        REQUIRE(khaoz_text_font_glyph_bounds(font.token(), U'x', &glyph, &refusal) == KHAOZ_OK);
        CHECK(glyph.left < glyph.right);
        CHECK(glyph.right < 1);
        CHECK(glyph.top < -0.3F);
        CHECK(glyph.top > -1);

        REQUIRE(khaoz_text_font_glyph_bounds(font.token(), 0x10ffff, &glyph, &refusal) == KHAOZ_OK);
        CHECK(glyph.left == 0);
        CHECK(glyph.right == 0);
        CHECK(glyph.top == 0);
        CHECK(glyph.bottom == 0);
        CHECK(khaoz_text_font_glyph_bounds(font.token(), 0xd800, &glyph, &refusal) != KHAOZ_OK);
        CHECK(refusal.reason == KHAOZ_TEXT_REASON_RANGE);
    }

    TEST_CASE("Each wrong argument is refused with its own reason") {
        const bytes shipped = shipped_file();
        const open_font font{shipped};
        constexpr float infinite = std::numeric_limits<float>::infinity();
        constexpr float above = KHAOZ_TEXT_MAX_NUMBER * 2;
        constexpr std::array<uint16_t, 3> text{'a', ' ', 'b'};
        khaoz_text_refusal refusal{};

        khaoz_text_font_token token = 0;
        const khaoz_text_font_desc good_font{sizeof(good_font), KHAOZ_TEXT_DESCRIPTOR_VERSION, shipped.data(),
                                             shipped.size()};
        const auto create = [&](auto change) {
            khaoz_text_font_desc desc = good_font;
            change(desc);
            CHECK(khaoz_text_font_create(&desc, &token, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(token == 0);
            return refusal.reason;
        };
        CHECK(create([](auto& desc) { --desc.size; }) == KHAOZ_TEXT_REASON_DESCRIPTOR);
        CHECK(create([](auto& desc) { ++desc.version; }) == KHAOZ_TEXT_REASON_DESCRIPTOR);
        CHECK(create([](auto& desc) { desc.bytes = nullptr; }) == KHAOZ_TEXT_REASON_COUNT);
        CHECK(create([](auto& desc) { desc.byte_count = KHAOZ_TEXT_MAX_FONT_BYTES + 1; }) == KHAOZ_TEXT_REASON_COUNT);
        bytes other_format = shipped;
        put32(other_format, 0, tag("OTTO"));
        CHECK(refusal_of(other_format).reason == KHAOZ_TEXT_REASON_FONT_FORMAT);

        khaoz_text_break_desc good{};
        good.size = sizeof(good);
        good.version = KHAOZ_TEXT_DESCRIPTOR_VERSION;
        good.style = kerned;
        good.max_width = 100;
        good.text = text.data();
        good.unit_count = static_cast<uint32_t>(text.size());
        std::array<khaoz_text_line, 2> lines{};
        khaoz_text_break_result result{};
        const auto split = [&](auto change) {
            khaoz_text_break_desc desc = good;
            change(desc);
            khaoz_text_break(font.token(), &desc, lines.data(), static_cast<uint32_t>(lines.size()), &result, &refusal);
            CHECK(refusal.font == font.token());
            return refusal.reason;
        };
        CHECK(split([](auto&) {}) == KHAOZ_TEXT_REASON_NONE);
        CHECK(split([](auto& desc) { ++desc.size; }) == KHAOZ_TEXT_REASON_DESCRIPTOR);
        CHECK(split([](auto& desc) { --desc.version; }) == KHAOZ_TEXT_REASON_DESCRIPTOR);
        CHECK(split([](auto& desc) { desc.style.size = infinite; }) == KHAOZ_TEXT_REASON_NONFINITE);
        CHECK(split([](auto& desc) { desc.style.spacing = -infinite; }) == KHAOZ_TEXT_REASON_NONFINITE);
        CHECK(split([](auto& desc) { desc.max_width = infinite - infinite; }) == KHAOZ_TEXT_REASON_NONFINITE);
        CHECK(split([](auto& desc) { desc.style.size = -1; }) == KHAOZ_TEXT_REASON_RANGE);
        CHECK(split([](auto& desc) { desc.style.spacing = -above; }) == KHAOZ_TEXT_REASON_RANGE);
        CHECK(split([](auto& desc) { desc.style.thicken = infinite; }) == KHAOZ_TEXT_REASON_NONFINITE);
        CHECK(split([](auto& desc) { desc.style.thicken = -0.1F; }) == KHAOZ_TEXT_REASON_RANGE);
        CHECK(split([](auto& desc) { desc.style.thicken = 16.1F; }) == KHAOZ_TEXT_REASON_RANGE);
        CHECK(split([](auto& desc) { desc.max_width = -1; }) == KHAOZ_TEXT_REASON_RANGE);
        CHECK(split([](auto& desc) { desc.max_width = above; }) == KHAOZ_TEXT_REASON_RANGE);
        CHECK(split([](auto& desc) { desc.start = 4; }) == KHAOZ_TEXT_REASON_RANGE);
        CHECK(split([](auto& desc) { desc.style.flags = KHAOZ_TEXT_ELLIPSIS; }) == KHAOZ_TEXT_REASON_FLAGS);
        CHECK(split([](auto& desc) { desc.options = 16; }) == KHAOZ_TEXT_REASON_FLAGS);
        CHECK(split([](auto& desc) { desc.align = 3; }) == KHAOZ_TEXT_REASON_FLAGS);
        CHECK(split([](auto& desc) { desc.text = nullptr; }) == KHAOZ_TEXT_REASON_COUNT);
        CHECK(split([](auto& desc) { desc.unit_count = KHAOZ_TEXT_MAX_UNITS + 1; }) == KHAOZ_TEXT_REASON_COUNT);
        khaoz_text_break(font.token(), &good, lines.data(), 0, &result, &refusal);
        CHECK(refusal.reason == KHAOZ_TEXT_REASON_COUNT);

        float width = 0;
        khaoz_text_style unknown = kerned;
        unknown.flags = 16;
        khaoz_text_measure(font.token(), &unknown, text.data(), static_cast<uint32_t>(text.size()), &width, &refusal);
        CHECK(refusal.reason == KHAOZ_TEXT_REASON_FLAGS);
        khaoz_text_measure(font.token(), &kerned, text.data(), static_cast<uint32_t>(text.size()), nullptr, &refusal);
        CHECK(refusal.reason == KHAOZ_TEXT_REASON_DESCRIPTOR);
        khaoz_text_metrics metrics{};
        khaoz_text_font_metrics(font.token(), -infinite, &metrics, &refusal);
        CHECK(refusal.reason == KHAOZ_TEXT_REASON_NONFINITE);
        khaoz_text_font_destroy(font.token() + 1, &refusal);
        CHECK(refusal.reason == KHAOZ_TEXT_REASON_TOKEN);
    }

    TEST_CASE("Any thread measures and a font outlives its token while one still uses it") {
        const bytes shipped = shipped_file();
        const open_font control{shipped};
        const float expected = control.measure(u"AVATAR", kerned);
        constexpr std::array<uint16_t, 6> text{'A', 'V', 'A', 'T', 'A', 'R'};
        khaoz_text_font_token token = 0;
        khaoz_text_refusal refusal{};
        REQUIRE(open(shipped, token, refusal) == KHAOZ_OK);

        std::atomic<int> measured{0};
        std::atomic<int> wrong{0};
        std::latch started{4};
        std::vector<std::thread> threads;
        threads.reserve(4);
        for (int thread = 0; thread < 4; ++thread) {
            threads.emplace_back([&] {
                float width = 0;
                khaoz_text_refusal closed{};
                for (int round = 0;; ++round) {
                    const auto status = khaoz_text_measure(token, &kerned, text.data(),
                                                           static_cast<uint32_t>(text.size()), &width, &closed);
                    if (round == 0)
                        started.count_down();
                    if (status != KHAOZ_OK)
                        break;
                    measured += 1;
                    wrong += width == expected ? 0 : 1;
                }
                wrong += closed.reason == KHAOZ_TEXT_REASON_TOKEN ? 0 : 1;
            });
        }
        started.wait();
        CHECK(khaoz_text_font_destroy(token, &refusal) == KHAOZ_OK);
        for (std::thread& thread : threads)
            thread.join();
        CHECK(measured >= 4);
        CHECK(wrong == 0);
        CHECK(khaoz_text_font_destroy(token, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
    }
}
