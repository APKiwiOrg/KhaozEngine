#include "font.hpp"

#include "font_refusal.hpp"
#include "font_tables.hpp"

#include <algorithm>
#include <array>

namespace khaoz::render::text {
namespace {

std::vector<uint8_t> checked_copy(std::span<const uint8_t> file) {
    check_tables(file);
    return {file.begin(), file.end()};
}

letter_lines read_lines(const truetype& file) {
    const auto top = [&](char32_t code) { return file.vertical_box(file.find(code)).top; };
    letter_lines result;
    result.flat_small = top(U'x');
    std::array round{top(U'r'), top(U'o'), top(U'e'), top(U's'), top(U'c')};
    std::ranges::sort(round);
    result.round_small = std::max(round[2], result.flat_small);
    result.reach = (result.round_small - result.flat_small) * 3 / 2;
    result.em = file.vertical().em;
    result.descender = file.vertical_box(file.find(U'p')).bottom;
    result.figure = top(U'7');
    result.capital = top(U'H');
    result.ascender = top(U'd');
    return result;
}

bool is_control(char32_t code) { return code < 0x20 || (code >= 0x7f && code < 0xa0); }

} // namespace

font::font(std::span<const uint8_t> file) : bytes_(checked_copy(file)), file_(bytes_), vertical_(file_.vertical()) {
    missing_ = read(U'?');
    for (char32_t code = 0; code < latin_.size(); ++code)
        latin_[code] = read(code);
    for (char32_t code = U'0'; code <= U'9'; ++code) {
        latin_[code].figure = true;
        figure_advance_ = std::max(figure_advance_, int{latin_[code].advance});
    }
    for (size_t pair = 0; pair < ascii_pairs_.size(); ++pair) {
        const glyph& left = latin_[U' ' + pair / glyph::ascii_count];
        const glyph& right = latin_[U' ' + pair % glyph::ascii_count];
        ascii_pairs_[pair] = static_cast<int16_t>(file_.kerning(left.index, right.index));
    }
    lines_ = read_lines(file_);
    capital_height_ = file_.vertical_box(file_.find(U'H')).top;
    if (capital_height_ == 0)
        capital_height_ = vertical_.ascent / 2;
}

glyph font::read(char32_t code) const {
    if (is_control(code))
        return {};
    const uint32_t index = file_.find(code);
    if (index == 0)
        return missing_;
    const uint8_t ascii = code < 0x7f ? static_cast<uint8_t>(code - U' ') : glyph::ascii_count;
    return {static_cast<uint16_t>(index), static_cast<int16_t>(file_.advance(index)), ascii, false};
}

int font::kerning(glyph left, glyph right) const {
    if (left.ascii < glyph::ascii_count && right.ascii < glyph::ascii_count)
        return ascii_pairs_[size_t{left.ascii} * glyph::ascii_count + right.ascii];
    return file_.kerning(left.index, right.index);
}

float font::scale(float size) const noexcept { return size / static_cast<float>(vertical_.em); }

float font::capital_height(float size) const noexcept { return static_cast<float>(capital_height_) * scale(size); }

float font::growth(float size, float thicken) const noexcept {
    // With more than this part of the size, the openings of an "a" or an "e" fill up in small text.
    constexpr float most = 1.0F / 24;
    return std::min(thicken / size, most) * static_cast<float>(vertical_.em) / 2;
}

khaoz_text_metrics font::metrics(float size) const noexcept {
    const float pixels = scale(size);
    const int line = vertical_.ascent - vertical_.descent + vertical_.line_gap;
    return {static_cast<float>(vertical_.ascent) * pixels, static_cast<float>(-vertical_.descent) * pixels,
            static_cast<float>(line) * pixels};
}

} // namespace khaoz::render::text
