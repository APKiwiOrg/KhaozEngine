#include "font.hpp"

#include "font_refusal.hpp"
#include "font_tables.hpp"

#include <algorithm>

namespace khaoz::render::text {
namespace {

std::vector<uint8_t> checked_copy(std::span<const uint8_t> file) {
    check_tables(file);
    return {file.begin(), file.end()};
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

glyph font::find(char32_t code) const { return code < latin_.size() ? latin_[code] : read(code); }

int font::kerning(const glyph& left, const glyph& right) const {
    if (left.ascii < glyph::ascii_count && right.ascii < glyph::ascii_count)
        return ascii_pairs_[size_t{left.ascii} * glyph::ascii_count + right.ascii];
    return file_.kerning(left.index, right.index);
}

float font::scale(float size) const noexcept { return size / static_cast<float>(vertical_.ascent - vertical_.descent); }

khaoz_text_metrics font::metrics(float size) const noexcept {
    const float pixels = scale(size);
    const int line = vertical_.ascent - vertical_.descent + vertical_.line_gap;
    return {static_cast<float>(vertical_.ascent) * pixels, static_cast<float>(-vertical_.descent) * pixels,
            static_cast<float>(line) * pixels};
}

} // namespace khaoz::render::text
