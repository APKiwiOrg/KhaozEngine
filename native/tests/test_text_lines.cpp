#include "text_test_font.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <initializer_list>
#include <string>
#include <string_view>
#include <vector>

namespace {

using namespace khaoz::test::text;

constexpr khaoz_text_style normal{16, 0, 0, 0};
constexpr uint32_t words = 0;
constexpr uint32_t cut = KHAOZ_TEXT_BREAK_LONG_WORDS;
constexpr uint32_t keep = KHAOZ_TEXT_BREAK_KEEP_SPACES;
constexpr uint32_t dots = KHAOZ_TEXT_BREAK_ELLIPSIS;

struct request {
    std::u16string_view text;
    float max_width;
    uint32_t options{};
    khaoz_text_style style{normal};
    uint32_t align{};
    uint32_t capacity{64};
    uint32_t start{};
};

struct broken {
    std::vector<khaoz_text_line> lines;
    khaoz_text_break_result result{};
};

broken split(const open_font& font, const request& of) {
    const std::vector<uint16_t> units(of.text.begin(), of.text.end());
    khaoz_text_break_desc desc{};
    desc.size = sizeof(desc);
    desc.version = KHAOZ_TEXT_DESCRIPTOR_VERSION;
    desc.style = of.style;
    desc.max_width = of.max_width;
    desc.align = of.align;
    desc.options = of.options;
    desc.start = of.start;
    desc.unit_count = static_cast<uint32_t>(units.size());
    desc.text = units.data();
    broken made{std::vector<khaoz_text_line>(of.capacity)};
    khaoz_text_refusal refusal{};
    REQUIRE(khaoz_text_break(font.token(), &desc, made.lines.data(), of.capacity, &made.result, &refusal) == KHAOZ_OK);
    made.lines.resize(made.result.line_count);
    return made;
}

// What the flags of a line leave to draw, with an ellipsis as one character.
std::u16string shown(std::u16string_view text, const khaoz_text_line& line) {
    std::u16string result;
    for (const char16_t unit : text.substr(line.start, line.unit_count)) {
        if ((line.flags & KHAOZ_TEXT_COLLAPSE_SPACES) != 0 && unit == u' ' && result.ends_with(u' '))
            continue;
        result += unit;
    }
    if ((line.flags & KHAOZ_TEXT_ELLIPSIS) != 0)
        result += u'\u2026';
    return result;
}

std::u16string joined(std::u16string_view text, const broken& made) {
    std::u16string result;
    for (const khaoz_text_line& line : made.lines)
        result += (result.empty() && &line == made.lines.data() ? u"" : u"|") + shown(text, line);
    return result;
}

std::string readable(std::u16string_view text) {
    std::string result;
    for (const char16_t unit : text)
        result += unit < 0x7f ? static_cast<char>(unit) : '#';
    return result;
}

} // namespace

TEST_SUITE("TextLines") {
    TEST_CASE("Lines break at spaces, at line breaks and inside long words when asked") {
        const open_font font{shipped_file()};
        struct row {
            std::u16string_view text;
            // The widest text that still fits.
            std::u16string_view fits;
            uint32_t options;
            std::u16string_view expected;
        };
        for (const row& of : std::initializer_list<row>{
                 {u"aaaaa bbbbb ccccc ddddd", u"aaaaa bbbbb", words, u"aaaaa bbbbb|ccccc ddddd"},
                 {u"tiny enormouslylongword tiny", u"enormo", words, u"tiny|enormouslylongword|tiny"},
                 {u"oooooooo oo", u"ooo", cut, u"ooo|ooo|oo|oo"},
                 {u"oooo o oo", u"ooo o", cut, u"oooo|o oo"},
                 {u"oo ooooooo o", u"oooo", cut, u"oo|oooo|ooo|o"},
                 {u"ooo", u"", cut, u"o|o|o"},
                 {u"ooo", u"", words, u"ooo"},
                 {u"  a  b   c  ", u"wwwwwwwwwwww", words, u"a b c"},
                 {u"  a  b   c  ", u"wwwwwwwwwwww", keep, u"a  b   c"},
                 {u"aa  bb", u"aa bb", words, u"aa bb"},
                 {u"aa  bb", u"aa bb", keep, u"aa|bb"},
                 {u"one\ntwo\r\nthree", u"wwwwwwwwwwww", words, u"one|two|three"},
                 {u"a\n\nb", u"wwwwww", words, u"a||b"},
                 {u"a \n \r\n b", u"wwwwww", keep, u"a||b"},
                 {u"a\n", u"wwwwww", words, u"a|"},
                 {u"\na", u"wwwwww", words, u"|a"},
                 {u"\n", u"wwwwww", words, u"|"},
                 {u"a\n  ", u"wwwwww", words, u"a|"},
                 {u"a\rb", u"wwwwww", words, u"a\rb"},
                 {u"aa bb cc\ndd", u"aa bb", words, u"aa bb|cc|dd"},
             }) {
            CAPTURE(readable(of.text));
            CAPTURE(of.options);
            const auto made = split(font, {of.text, font.measure(of.fits, normal), of.options});
            CHECK(readable(joined(of.text, made)) == readable(of.expected));
            CHECK(made.result.next == KHAOZ_TEXT_END);
        }
        CHECK(split(font, {u"", 100}).lines.empty());
        const auto spaces = split(font, {u"   ", 100});
        CHECK(spaces.lines.empty());
        CHECK(spaces.result.next == KHAOZ_TEXT_END);
    }

    TEST_CASE("A line is as wide as its own text measured with its flags") {
        const open_font font{shipped_file()};
        const std::u16string_view text = u"AVATAR  To. Wort, 1.234,50  \u00c4rger\tim T\u00f6pferhandwerk\n"
                                         u"Ty 11:47 LTA  Donaudampfschifffahrtsgesellschaft \u6f22";
        for (const uint32_t options : {words, cut, keep, cut | keep | dots}) {
            for (const uint32_t flags : {0U, uint32_t{KHAOZ_TEXT_NO_KERNING}, uint32_t{KHAOZ_TEXT_EQUAL_FIGURES}}) {
                const khaoz_text_style style{15.5F, 0.75F, 0, flags};
                const auto made = split(font, {text, 90, options, style});
                CHECK(made.lines.size() > 4);
                float widest = 0;
                for (const khaoz_text_line& line : made.lines) {
                    CAPTURE(readable(shown(text, line)));
                    khaoz_text_style own = style;
                    own.flags = line.flags;
                    CHECK((line.flags & flags) == flags);
                    CHECK(line.width == font.measure(text.substr(line.start, line.unit_count), own));
                    CHECK((line.width <= 90 || (options & cut) == 0));
                    widest = std::max(widest, line.width);
                }
                CHECK(made.result.width == widest);
            }
        }
    }

    TEST_CASE("A width that was measured holds its own text") {
        const open_font font{shipped_file()};
        for (const std::u16string_view text : {u"AV To Wo", u"Ta.", u"1.234,50 Te"}) {
            const auto made = split(font, {text, font.measure(text, normal), keep});
            CHECK(made.lines.size() == 1);
        }
    }

    TEST_CASE("Lines read in several calls are the lines of one call") {
        const open_font font{shipped_file()};
        const std::u16string_view text = u" ab cd\n\nooooooooooo ef gh \n i\n";
        for (const uint32_t options : {words, cut, keep}) {
            request of{text, font.measure(u"ooooo", normal), options};
            const auto whole = split(font, of);
            CHECK(whole.lines.size() >= 6);
            std::vector<khaoz_text_line> parts;
            while (of.start != KHAOZ_TEXT_END) {
                of.capacity = parts.size() % 2 == 0 ? 1 : 2;
                const auto part = split(font, of);
                REQUIRE_FALSE(part.lines.empty());
                parts.insert(parts.end(), part.lines.begin(), part.lines.end());
                REQUIRE(parts.size() <= whole.lines.size());
                of.start = part.result.next;
            }
            CHECK(std::ranges::equal(parts, whole.lines, [](const auto& left, const auto& right) {
                return left.start == right.start && left.unit_count == right.unit_count && left.width == right.width &&
                       left.flags == right.flags;
            }));
        }
    }

    TEST_CASE("Alignment places each line in the room by its own width") {
        const open_font font{shipped_file()};
        const std::u16string_view text = u"a\nwwwwww\n";
        const auto place = [&](uint32_t align, float room) {
            return split(font, {text, room, words, normal, align}).lines;
        };
        for (const float room : {100.0F, 20.0F}) {
            const auto left = place(KHAOZ_TEXT_ALIGN_LEFT, room);
            const auto center = place(KHAOZ_TEXT_ALIGN_CENTER, room);
            const auto right = place(KHAOZ_TEXT_ALIGN_RIGHT, room);
            REQUIRE(center.size() == 3);
            for (size_t index = 0; index < center.size(); ++index) {
                const float width = center[index].width;
                CHECK(left[index].x == 0);
                CHECK(center[index].x == doctest::Approx((room - width) / 2));
                CHECK(right[index].x == doctest::Approx(room - width));
            }
        }
    }

    TEST_CASE("An ellipsis marks what a line leaves out") {
        const bytes shipped = shipped_file();
        const open_font font{shipped};
        struct row {
            std::u16string_view text;
            std::u16string_view fits;
            uint32_t capacity;
            uint32_t options;
            std::u16string_view expected;
        };
        for (const row& of : std::initializer_list<row>{
                 {u"aaa bbbbbb cc", u"aaa bbb\u2026", 1, dots, u"aaa bbb\u2026"},
                 {u"aaa bbbbbb cc", u"aaa \u2026", 1, dots, u"aaa\u2026"},
                 {u"aaa bbbbbb cc", u"aaa bbbbbb cc", 1, dots, u"aaa bbbbbb cc"},
                 {u"aa bb cc dd ee", u"cc d\u2026", 2, dots, u"aa bb|cc d\u2026"},
                 {u"aa bb cc dd ee", u"aa bb", 2, words, u"aa bb|cc dd"},
                 {u"aa  bb  cc", u"aa bb\u2026", 1, dots, u"aa bb\u2026"},
                 {u"aa  bb  cc", u"aa  bb\u2026", 1, dots | keep, u"aa  bb\u2026"},
                 {u"one\ntwo", u"wwwwwwwwww", 1, dots, u"one\u2026"},
                 {u"one\n\n", u"wwwwwwwwww", 1, dots, u"one"},
                 {u"\nword", u"wwwwwwwwww", 1, dots, u"\u2026"},
                 {u"aa ooooooooo bb", u"ooooo\u2026", 8, dots, u"aa|ooooo\u2026|bb"},
                 {u"ooooooooo", u"ooooo\u2026", 8, dots, u"ooooo\u2026"},
                 {u"ooooooooo", u"ooooo", 8, dots | cut, u"ooooo|oooo"},
                 {u"word", u"", 1, dots, u"\u2026"},
             }) {
            CAPTURE(readable(of.text));
            CAPTURE(of.capacity);
            const auto made = split(font, {of.text, font.measure(of.fits, normal), of.options, normal, 0, of.capacity});
            CHECK(readable(joined(of.text, made)) == readable(of.expected));
        }

        const khaoz_text_style ended{16, 0, 0, KHAOZ_TEXT_ELLIPSIS};
        CHECK(font.measure(u"word", ended) == font.measure(u"word\u2026", normal));
        font_file file = font_file::read(shipped);
        bytes& characters = file["cmap"];
        const uint32_t without_ellipsis = file.letter(U'\u2026');
        REQUIRE(without_ellipsis != 0);
        for (size_t index = 0; index < u16(characters, 2); ++index) {
            const size_t start = u32(characters, 4 + index * 8 + 4);
            const size_t doubled = u16(characters, start + 6);
            for (size_t at = start + 14; at < start + 14 + doubled; at += 2) {
                if (u16(characters, at) >= 0x2026 && u16(characters, at + doubled + 2) <= 0x2026)
                    put16(characters, at + doubled + 2, 0x2027);
            }
        }
        REQUIRE(file.letter(U'\u2026') == 0);
        const open_font plain{file.write()};
        CHECK(plain.measure(u"word", ended) == plain.measure(u"word...", normal));
    }

    TEST_CASE("No wrap preserves explicit line ends and shortens an overwide line only when asked") {
        const open_font font{shipped_file()};
        constexpr std::u16string_view text = u"one two    \r\nend\n";
        constexpr uint32_t no_wrap = KHAOZ_TEXT_BREAK_NO_WRAP;
        const float width = font.measure(u"one\u2026", normal);
        const auto clipped = split(font, {text, width, no_wrap});
        CHECK(readable(joined(text, clipped)) == readable(u"one two|end|"));
        REQUIRE(clipped.lines.size() == 3);
        CHECK(clipped.lines[0].width == font.measure(u"one two", normal));

        const auto shortened = split(font, {text, width, no_wrap | dots});
        CHECK(readable(joined(text, shortened)) == readable(u"one\u2026|end|"));
    }

    TEST_CASE("The longest text is one word that is cut in a single pass") {
        const open_font font{shipped_file()};
        const std::u16string text(KHAOZ_TEXT_MAX_UNITS, u'o');
        request of{text, font.measure(u"oooooooo", normal), cut, normal, 0, KHAOZ_TEXT_MAX_UNITS / 8};
        const auto made = split(font, of);
        CHECK(made.lines.size() == KHAOZ_TEXT_MAX_UNITS / 8);
        CHECK(made.result.next == KHAOZ_TEXT_END);
        CHECK(std::ranges::all_of(made.lines, [](const khaoz_text_line& line) { return line.unit_count == 8; }));
    }

    TEST_CASE("A surrogate pair stays whole when even one character is too wide") {
        const open_font font{shipped_file()};
        const std::u16string face{char16_t{0xd83d}, char16_t{0xde00}};
        const std::u16string text = face + face + u"a";
        const auto made = split(font, {text, 1, cut});
        REQUIRE(made.lines.size() == 3);
        CHECK(made.lines[0].unit_count == 2);
        CHECK(made.lines[1].start == 2);
        CHECK(made.lines[1].unit_count == 2);
        CHECK(made.lines[2].unit_count == 1);
    }
}
