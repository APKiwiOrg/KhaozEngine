#include "text_test_font.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <limits>
#include <random>
#include <string>
#include <string_view>
#include <vector>

namespace {

using namespace khaoz::test::text;

constexpr khaoz_text_style small{16, 0, 0, 0};
constexpr khaoz_text_style large{32, 0, 0, 0};
constexpr uint32_t dots = KHAOZ_TEXT_BREAK_ELLIPSIS;

struct limits {
    float max_width{1000};
    uint32_t options{};
    uint32_t line_capacity{16};
    uint32_t align{};
    uint32_t start{};
};

struct laid_out {
    std::u16string text;
    std::vector<khaoz_text_paragraph_line> lines;
    std::vector<khaoz_text_run> runs;
    khaoz_text_paragraph_result result{};
    khaoz_text_refusal refusal{};

    // "piece:text" of each run, with bars between the lines.
    [[nodiscard]] std::string shown() const {
        std::string all;
        for (const khaoz_text_paragraph_line& line : lines) {
            if (&line != lines.data())
                all += '|';
            for (uint32_t index = line.first_run; index < line.first_run + line.run_count; ++index) {
                const khaoz_text_run& run = runs[index];
                all += (index == line.first_run ? "" : " ") + std::to_string(run.piece) + ":";
                for (const char16_t unit : text.substr(run.start, run.unit_count))
                    all += unit == KHAOZ_TEXT_GAP ? '#' : static_cast<char>(unit);
                all += (run.flags & KHAOZ_TEXT_ELLIPSIS) != 0 ? "..." : "";
            }
        }
        return all;
    }
};

struct paragraph {
    std::u16string text;
    std::vector<khaoz_text_piece> pieces;

    paragraph& add(const open_font& font, std::u16string_view part, const khaoz_text_style& style = small,
                   float line_height = 20) {
        text += part;
        pieces.push_back({font.token(), style, static_cast<uint32_t>(part.size()), line_height, 0, 0});
        return *this;
    }
    paragraph& gap(float width, float height, float shift = 0) {
        text += char16_t{KHAOZ_TEXT_GAP};
        pieces.push_back({0, {}, 1, height, width, shift});
        return *this;
    }

    [[nodiscard]] laid_out lay_out(const limits& of = {}) const {
        const std::vector<uint16_t> units(text.begin(), text.end());
        const khaoz_text_paragraph_desc desc{sizeof(desc),
                                             KHAOZ_TEXT_DESCRIPTOR_VERSION,
                                             pieces.data(),
                                             units.data(),
                                             static_cast<uint32_t>(pieces.size()),
                                             static_cast<uint32_t>(units.size()),
                                             of.start,
                                             of.max_width,
                                             of.align,
                                             of.options};
        laid_out made{text, std::vector<khaoz_text_paragraph_line>(of.line_capacity), {}};
        made.runs.resize(pieces.size() + size_t{2} * of.line_capacity);
        khaoz_text_break_pieces(&desc, made.lines.data(), of.line_capacity, made.runs.data(),
                                static_cast<uint32_t>(made.runs.size()), &made.result, &made.refusal);
        CHECK(made.refusal.reason == KHAOZ_TEXT_REASON_NONE);
        made.lines.resize(made.result.line_count);
        made.runs.resize(made.result.run_count);
        return made;
    }
};

// Lines of one piece and of the same text cut into pieces.
void check_cut(const open_font& font, const laid_out& whole, const laid_out& cut, const paragraph& of) {
    REQUIRE(cut.lines.size() == whole.lines.size());
    CHECK(cut.result.next == whole.result.next);
    for (size_t index = 0; index < cut.lines.size(); ++index) {
        const auto& line = cut.lines[index];
        CHECK(line.width == doctest::Approx(whole.lines[index].width));
        CHECK(line.baseline == doctest::Approx(whole.lines[index].baseline));
        if (line.run_count == 0) {
            CHECK(whole.lines[index].run_count == 0);
            continue;
        }
        const auto& expected = whole.runs[whole.lines[index].first_run];
        const auto& last = cut.runs[line.first_run + line.run_count - 1];
        CHECK(cut.runs[line.first_run].start == expected.start);
        CHECK(last.start + last.unit_count == expected.start + expected.unit_count);
        CHECK(last.flags == expected.flags);
        float x = line.x;
        for (uint32_t run = line.first_run; run < line.first_run + line.run_count; ++run) {
            const auto& part = cut.runs[run];
            khaoz_text_style style = of.pieces[part.piece].style;
            style.flags = part.flags;
            CHECK(part.line == index);
            CHECK(part.x == doctest::Approx(x));
            CHECK(part.y == line.baseline);
            CHECK(part.width == font.measure(cut.text.substr(part.start, part.unit_count), style));
            x += part.width;
        }
        CHECK(x == doctest::Approx(line.x + line.width));
    }
}

} // namespace

TEST_SUITE("TextParagraph") {
    TEST_CASE("A text cut into pieces of one style keeps its lines") {
        const open_font font{shipped_file()};
        constexpr khaoz_text_style style{15, 0, 0.3F, KHAOZ_TEXT_NO_KERNING};
        constexpr std::array<std::u16string_view, 9> parts{u"a",  u"Iron", u"ore",        u"  ",         u" ",
                                                           u"\n", u"\r\n", u"\U0001F600", u"wonderfully"};
        // NOLINTNEXTLINE(bugprone-random-generator-seed): The same texts are cut in the same places on each machine.
        std::mt19937 random{20270101};
        const auto below = [&](uint32_t end) { return static_cast<uint32_t>(random() % end); };
        for (int round = 0; round < 400; ++round) {
            std::u16string text;
            for (uint32_t part = below(24); part != 0; --part)
                text += parts[below(static_cast<uint32_t>(parts.size()))];
            const limits of{30.03F + static_cast<float>(below(200)), below(8), 1 + below(12), below(3)};
            paragraph whole;
            whole.add(font, text, style);
            paragraph cut;
            for (size_t at = 0; at < text.size();) {
                size_t units = std::min<size_t>(below(7), text.size() - at);
                // Half of a pair is a letter of its own.
                if (at + units < text.size() && text[at + units] >= 0xdc00 && text[at + units] < 0xe000)
                    ++units;
                cut.add(font, std::u16string_view{text}.substr(at, units), style);
                at += units;
            }
            CAPTURE(round);
            check_cut(font, whole.lay_out(of), cut.lay_out(of), cut);
        }
    }

    TEST_CASE("A line breaks at a space and never because a piece ends") {
        const open_font font{shipped_file()};
        const float room = font.measure(u"12 Iro", small);
        paragraph joined;
        joined.add(font, u"12 Iro").add(font, u"n").add(font, u"ore left");
        CHECK(joined.lay_out({room}).shown() == "0:12|0:Iro 1:n 2:ore|2:left");
        CHECK(joined.lay_out({room, KHAOZ_TEXT_BREAK_LONG_WORDS}).shown() == "0:12|0:Iro 1:n 2:o|2:re|2:left");
        paragraph icon;
        icon.add(font, u"12 Iro").gap(10, 10).add(font, u"ore left");
        CHECK(icon.lay_out({room}).shown() == "0:12|0:Iro 1:# 2:ore|2:left");
        CHECK(icon.lay_out({room + 5, KHAOZ_TEXT_BREAK_LONG_WORDS}).shown() == "0:12|0:Iro 1:# 2:or|2:e left");
        paragraph line_end;
        line_end.add(font, u"a\r").add(font, u"\nb");
        CHECK(line_end.lay_out().shown() == "0:a|1:b");
    }

    TEST_CASE("Spaces at a border count once where the first of them stands") {
        const open_font font{shipped_file()};
        paragraph of;
        of.add(font, u"a  ", large).add(font, u"  ").add(font, u" b").add(font, u" c");
        const auto once = of.lay_out();
        CHECK(once.shown() == "0:a   2:b 3: c");
        CHECK(once.runs[1].x == font.measure(u"a ", large));
        CHECK(once.lines[0].width ==
              doctest::Approx(font.measure(u"a ", large) + font.measure(u"b", small) + font.measure(u" c", small)));
        const auto all = of.lay_out({.options = KHAOZ_TEXT_BREAK_KEEP_SPACES});
        CHECK(all.shown() == "0:a   1:   2: b 3: c");
        CHECK(of.lay_out({.max_width = 1}).shown() == "0:a|2:b|3:c");
    }

    TEST_CASE("Letters at a border do not kern and keep the spacing of the left one") {
        const open_font font{shipped_file()};
        const khaoz_text_style wide{16, 3, 0, 0};
        REQUIRE(font.measure(u"AV", small) < font.measure(u"A", small) + font.measure(u"V", small));
        paragraph kerned;
        kerned.add(font, u"A").add(font, u"V");
        CHECK(kerned.lay_out().lines[0].width == font.measure(u"A", small) + font.measure(u"V", small));
        paragraph spaced;
        spaced.add(font, u"AA", wide).gap(10, 10).add(font, u"b").add(font, u"c", wide);
        const auto made = spaced.lay_out();
        CHECK(made.runs[1].x == font.measure(u"AA", wide) + 3);
        CHECK(made.runs[2].x == made.runs[1].x + 10);
        CHECK(made.runs[3].x == made.runs[2].x + font.measure(u"b", small));
        CHECK(made.lines[0].width == made.runs[3].x + font.measure(u"c", wide));
        paragraph empty;
        empty.add(font, u"a").add(font, u"", wide).add(font, u"b");
        CHECK(empty.lay_out().runs[1].x == font.measure(u"a", small));
    }

    TEST_CASE("The halves of a pair in two pieces are two letters that the font lacks") {
        const open_font font{shipped_file()};
        paragraph of;
        of.add(font, u"a\xd83d")
            .add(font, u"\xde00"
                       u"b");
        for (const uint32_t options : {uint32_t{0}, uint32_t{KHAOZ_TEXT_BREAK_LONG_WORDS}}) {
            const auto made = of.lay_out({.options = options});
            REQUIRE(made.runs.size() == 2);
            CHECK(made.runs[0].width == font.measure(u"a?", small));
            CHECK(made.runs[1].width == font.measure(u"?b", small));
            CHECK(made.lines[0].width == made.runs[1].x + made.runs[1].width);
        }
    }

    TEST_CASE("The pieces of a line share a baseline and the line holds the highest and the lowest") {
        const open_font font{shipped_file()};
        const auto above = [&](float size, float height) {
            khaoz_text_metrics metrics{};
            REQUIRE(khaoz_text_font_metrics(font.token(), size, &metrics, nullptr) == KHAOZ_OK);
            return metrics.ascent + (height - metrics.ascent - metrics.descent) / 2;
        };
        paragraph of;
        of.add(font, u"a ", small, 60)
            .add(font, u"b", large, 40)
            .add(font, u"\n\n", small, 20)
            .add(font, u"c", large, 40);
        const auto made = of.lay_out();
        REQUIRE(made.lines.size() == 3);
        CHECK(made.lines[0].baseline == doctest::Approx(above(16, 60)));
        CHECK(made.runs[0].y == made.lines[0].baseline);
        CHECK(made.runs[1].y == made.lines[0].baseline);
        // The larger letters reach further up than the smaller ones with more room, and less far down.
        CHECK(made.lines[0].height == doctest::Approx(60));
        CHECK(made.lines[1].run_count == 0);
        CHECK(made.lines[1].height == 20);
        CHECK(made.lines[1].baseline == doctest::Approx(60 + above(16, 20)));
        CHECK(made.lines[2].baseline == doctest::Approx(80 + above(32, 40)));
        CHECK(made.result.height == doctest::Approx(120));

        paragraph uneven;
        uneven.add(font, u"a", small, 20).add(font, u"b", large, 32);
        const auto both = uneven.lay_out().lines[0];
        CHECK(both.baseline == doctest::Approx(above(32, 32)));
        CHECK(both.height == doctest::Approx(above(32, 32) + std::max(32 - above(32, 32), 20 - above(16, 20))));
        paragraph ended;
        ended.add(font, u"a", small, 20).add(font, u"b\n", large, 50);
        REQUIRE(ended.lay_out().lines.size() == 2);
        CHECK(ended.lay_out().lines[1].height == 50);
        paragraph between;
        between.add(font, u"a\n", small, 20).add(font, u"\nb", large, 50);
        REQUIRE(between.lay_out().lines.size() == 3);
        CHECK(between.lay_out().lines[1].height == 50);
    }

    TEST_CASE("The middle of a gap stands on half of the capitals beside it") {
        const bytes shipped = shipped_file();
        const open_font font{shipped};
        font_file file = font_file::read(shipped);
        REQUIRE(u16(file["head"], 50) == 0);
        const size_t start = size_t{2} * u16(file["loca"], size_t{2} * file.letter(U'H'));
        const auto capitals = static_cast<float>(i16(file["glyf"], start + 8) * file.scale(16));
        paragraph of;
        of.gap(20, 12).add(font, u"text", small, 20).gap(20, 40).gap(5, 4, 1.5F).add(font, u"large", large, 20);
        const auto made = of.lay_out();
        const float baseline = made.lines[0].baseline;
        const auto middle = [&](size_t run) { return made.runs[run].y + of.pieces[made.runs[run].piece].height / 2; };
        CHECK(baseline - middle(0) == doctest::Approx(capitals / 2));
        CHECK(baseline - middle(2) == doctest::Approx(capitals / 2));
        CHECK(baseline - middle(3) == doctest::Approx(capitals / 2 - 1.5F));
        // The gap of 40 pixels reaches further than all text.
        CHECK(made.lines[0].baseline == doctest::Approx(20 + capitals / 2));
        CHECK(made.runs[2].y == doctest::Approx(0));
        CHECK(made.lines[0].height == doctest::Approx(40));

        paragraph alone;
        alone.gap(20, 12).gap(20, 8);
        const auto icons = alone.lay_out({.max_width = 30, .options = dots, .line_capacity = 1});
        CHECK(icons.shown() == "0:#");
        CHECK(icons.lines[0].width == 20);
        CHECK(icons.lines[0].height == 12);
    }

    TEST_CASE("The ellipsis takes the style of the piece in which it stands") {
        const open_font font{shipped_file()};
        const auto width = [&](std::u16string_view text, const khaoz_text_style& style) {
            return font.measure(text, style);
        };
        paragraph of;
        of.add(font, u"aa ").add(font, u"BB", large).gap(20, 10).add(font, u"WW dd");
        const auto shown = [&](float room) {
            return of.lay_out({.max_width = room, .options = dots, .line_capacity = 1}).shown();
        };
        const float before = width(u"aa ", small);
        CHECK(shown(before + width(u"BB", large) + 100) == "0:aa  1:BB 2:# 3:WW dd");
        CHECK(shown(before + width(u"BB\u2026", large) - 1) == "0:aa  1:B...");
        CHECK(shown(before + width(u"BB\u2026", large)) == "0:aa  1:BB...");
        CHECK(shown(before + width(u"BB", large) + 20 + width(u"\u2026", large)) == "0:aa  1:BB 2:# 1:...");
        CHECK(shown(before + width(u"BB", large) + 20 + width(u"W\u2026", small)) == "0:aa  1:BB 2:# 3:W...");
        CHECK(shown(width(u"aa\u2026", small)) == "0:aa...");
        CHECK(shown(1) == "0:...");

        const auto after_gap = of.lay_out({.max_width = before + width(u"BB", large) + 20 + width(u"\u2026", large),
                                           .options = dots,
                                           .line_capacity = 1});
        const auto& last = after_gap.runs.back();
        CHECK(last.unit_count == 0);
        CHECK(last.x == doctest::Approx(before + width(u"BB", large) + 20));
        CHECK(last.width == width(u"\u2026", large));
        CHECK(after_gap.lines[0].width == doctest::Approx(last.x + last.width));
    }

    TEST_CASE("A paragraph that is read in several calls has the lines of one call") {
        const open_font font{shipped_file()};
        paragraph of;
        of.add(font, u"one two ").add(font, u"three\n\nfour ", large).gap(9, 9).add(font, u" five six");
        limits part{.max_width = 70, .line_capacity = 32};
        const auto whole = of.lay_out(part);
        REQUIRE(whole.lines.size() == 5);
        part.line_capacity = 2;
        size_t line = 0;
        float top = 0;
        while (part.start != KHAOZ_TEXT_END) {
            const auto made = of.lay_out(part);
            for (const auto& here : made.lines) {
                REQUIRE(line < whole.lines.size());
                CHECK(here.width == whole.lines[line].width);
                CHECK(here.baseline + top == doctest::Approx(whole.lines[line].baseline));
                ++line;
            }
            top += made.result.height;
            part.start = made.result.next;
        }
        CHECK(line == whole.lines.size());
        CHECK(top == doctest::Approx(whole.result.height));
    }

    TEST_CASE("Pieces that cannot be used are refused with their reason and their number") {
        const open_font font{shipped_file()};
        paragraph good;
        good.add(font, u"ab ").gap(5, 5).add(font, u"cd");
        constexpr float infinite = std::numeric_limits<float>::infinity();
        std::array<khaoz_text_paragraph_line, 2> lines{};
        std::array<khaoz_text_run, 8> runs{};
        uint32_t run_capacity = 8;
        const auto refused = [&](auto change, uint32_t piece) {
            paragraph of = good;
            const std::vector<uint16_t> units(of.text.begin(), of.text.end());
            khaoz_text_paragraph_desc desc{
                sizeof(desc), KHAOZ_TEXT_DESCRIPTOR_VERSION, of.pieces.data(), units.data(), 3, 6, 0, 100, 0, 0};
            change(desc, of.pieces);
            khaoz_text_paragraph_result result{};
            khaoz_text_refusal refusal{};
            khaoz_text_break_pieces(&desc, lines.data(), static_cast<uint32_t>(lines.size()), runs.data(), run_capacity,
                                    &result, &refusal);
            CHECK(refusal.piece == piece);
            if (piece != KHAOZ_TEXT_END)
                CHECK(refusal.font == of.pieces[piece].font);
            return refusal.reason;
        };
        constexpr uint32_t none = KHAOZ_TEXT_END;
        CHECK(refused([](auto&, auto&) {}, none) == KHAOZ_TEXT_REASON_NONE);
        run_capacity = 2;
        CHECK(refused([](auto&, auto&) {}, none) == KHAOZ_TEXT_REASON_COUNT);
        run_capacity = 8;
        CHECK(refused([](auto& desc, auto&) { ++desc.size; }, none) == KHAOZ_TEXT_REASON_DESCRIPTOR);
        CHECK(refused([](auto& desc, auto&) { desc.start = 7; }, none) == KHAOZ_TEXT_REASON_RANGE);
        CHECK(refused([](auto& desc, auto&) { desc.max_width = -1; }, none) == KHAOZ_TEXT_REASON_RANGE);
        CHECK(refused([](auto& desc, auto&) { desc.options = 16; }, none) == KHAOZ_TEXT_REASON_FLAGS);
        CHECK(refused([](auto& desc, auto&) { desc.text = nullptr; }, none) == KHAOZ_TEXT_REASON_COUNT);
        CHECK(refused([](auto& desc, auto&) { desc.pieces = nullptr; }, none) == KHAOZ_TEXT_REASON_COUNT);
        CHECK(refused([](auto& desc, auto&) { desc.piece_count = 4097; }, none) == KHAOZ_TEXT_REASON_COUNT);
        CHECK(refused([](auto& desc, auto&) { desc.piece_count = 2; }, none) == KHAOZ_TEXT_REASON_COUNT);
        CHECK(refused([](auto&, auto& pieces) { ++pieces[2].unit_count; }, 2) == KHAOZ_TEXT_REASON_COUNT);
        CHECK(refused([](auto&, auto& pieces) { pieces[2].font = 0xffffff; }, 2) == KHAOZ_TEXT_REASON_TOKEN);
        CHECK(refused([](auto&, auto& pieces) { pieces[0].style.size = infinite; }, 0) == KHAOZ_TEXT_REASON_NONFINITE);
        CHECK(refused([](auto&, auto& pieces) { pieces[2].style.flags = 4; }, 2) == KHAOZ_TEXT_REASON_FLAGS);
        CHECK(refused([](auto&, auto& pieces) { pieces[0].height = -1; }, 0) == KHAOZ_TEXT_REASON_RANGE);
        CHECK(refused([](auto&, auto& pieces) { pieces[1].gap_width = -1; }, 1) == KHAOZ_TEXT_REASON_RANGE);
        CHECK(refused([](auto&, auto& pieces) { pieces[1].gap_shift = infinite; }, 1) == KHAOZ_TEXT_REASON_NONFINITE);
        CHECK(refused([](auto&, auto& pieces) { pieces[0].font = 0; }, 0) == KHAOZ_TEXT_REASON_GAP);
        CHECK(refused(
                  [](auto&, auto& pieces) {
                      pieces[0].unit_count = 2;
                      pieces[2].unit_count = 3;
                  },
                  1) == KHAOZ_TEXT_REASON_GAP);
        CHECK(refused([](auto&, auto& pieces) { pieces[1].unit_count = 0; }, 1) == KHAOZ_TEXT_REASON_GAP);
        CHECK(paragraph{}.lay_out().lines.empty());
    }
}
