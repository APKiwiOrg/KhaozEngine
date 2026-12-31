#include "pen.hpp"

namespace khaoz::render::text {

character read_character(std::span<const uint16_t> text, size_t at) {
    const char32_t first = text[at];
    if (first >= 0xd800 && first < 0xdc00 && at + 1 < text.size()) {
        if (const char32_t second = text[at + 1]; second >= 0xdc00 && second < 0xe000)
            return {0x10000 + ((first - 0xd800) << 10U) + (second - 0xdc00), 2};
    }
    return {first, 1};
}

pen::pen(const font& face, const khaoz_text_style& style)
    : face_(&face), scale_(face.scale(style.size)), spacing_(style.spacing),
      kerning_((style.flags & KHAOZ_TEXT_NO_KERNING) == 0),
      equal_figures_((style.flags & KHAOZ_TEXT_EQUAL_FIGURES) != 0),
      collapse_spaces_((style.flags & KHAOZ_TEXT_COLLAPSE_SPACES) != 0) {}

pen::letter pen::place(char32_t code) {
    const bool space = code == U' ';
    if (space && after_space_ && collapse_spaces_)
        return {};
    after_space_ = space;
    const glyph shape = face_->find(code);
    if (shape.index == 0)
        return {};

    float x = x_;
    if (last_.index != 0) {
        x += spacing_;
        if (kerning_ && !(equal_figures_ && (last_.figure || shape.figure)))
            x += static_cast<float>(face_->kerning(last_, shape)) * scale_;
    }
    const int advance = equal_figures_ && shape.figure ? face_->figure_advance() : shape.advance;
    const letter result{shape, x + static_cast<float>(advance - shape.advance) * 0.5F * scale_};
    x_ = x + static_cast<float>(advance) * scale_;
    last_ = shape;
    return result;
}

void pen::place(std::span<const uint16_t> text) {
    for (size_t at = 0; at < text.size();) {
        const character next = read_character(text, at);
        place(next.code);
        at += next.units;
    }
}

void pen::place_ellipsis() {
    constexpr char32_t ellipsis = 0x2026;
    if (face_->has(ellipsis)) {
        place(ellipsis);
        return;
    }
    for (int dot = 0; dot < 3; ++dot)
        place(U'.');
}

float measure(const font& face, const khaoz_text_style& style, std::span<const uint16_t> text) {
    pen line{face, style};
    line.place(text);
    if ((style.flags & KHAOZ_TEXT_ELLIPSIS) != 0)
        line.place_ellipsis();
    return line.width();
}

} // namespace khaoz::render::text
