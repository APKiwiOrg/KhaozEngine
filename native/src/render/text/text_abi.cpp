#include "font_refusal.hpp"
#include "font_registry.hpp"
#include "line_breaker.hpp"
#include "paragraph.hpp"
#include "pen.hpp"

#include "abi/abi_guard.hpp"
#include "common/fp_scope.hpp"

#include <algorithm>
#include <cmath>
#include <memory>
#include <new>
#include <span>
#include <vector>

namespace {

using namespace khaoz::render::text;

// The body says in the details which font and which piece it is about.
template <class Body> khaoz_status call_with_details(khaoz_text_refusal* refusal, const Body& body) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        khaoz_text_refusal details{KHAOZ_TEXT_REASON_NONE, 0, 0, KHAOZ_TEXT_END, 0};
        khaoz_status status = KHAOZ_OK;
        try {
            const khaoz::fp::FpScope scope;
            body(details);
        } catch (const refused& error) {
            details.reason = error.reason;
            details.table = error.table;
            khaoz::abi::set_last_error(error.what());
            status = KHAOZ_ERROR_INVALID_ARGUMENT;
        } catch (const std::bad_alloc&) {
            details.reason = KHAOZ_TEXT_REASON_ALLOCATION;
            khaoz::abi::set_last_error("Could not allocate text storage");
            status = KHAOZ_ERROR_OUT_OF_MEMORY;
        }
        if (refusal)
            *refusal = details;
        return status;
    });
}

template <class Body> khaoz_status call(khaoz_text_font_token font, khaoz_text_refusal* refusal, const Body& body) {
    return call_with_details(refusal, [&](khaoz_text_refusal& details) {
        details.font = font;
        body();
    });
}

void check_number(float value, float least) {
    if (!std::isfinite(value))
        throw refused{KHAOZ_TEXT_REASON_NONFINITE};
    if (value < least || value > KHAOZ_TEXT_MAX_NUMBER)
        throw refused{KHAOZ_TEXT_REASON_RANGE};
}

void check_style(const khaoz_text_style& style, uint32_t known_flags) {
    check_number(style.size, 0);
    check_number(style.spacing, -KHAOZ_TEXT_MAX_NUMBER);
    check_number(style.thicken, 0);
    if (style.thicken > KHAOZ_TEXT_MAX_THICKEN)
        throw refused{KHAOZ_TEXT_REASON_RANGE};
    if ((style.flags & ~known_flags) != 0)
        throw refused{KHAOZ_TEXT_REASON_FLAGS};
}

void check_text(const uint16_t* text, uint32_t unit_count) {
    if (unit_count > KHAOZ_TEXT_MAX_UNITS || (unit_count != 0 && !text))
        throw refused{KHAOZ_TEXT_REASON_COUNT};
}

line_limits checked_limits(float max_width, uint32_t align, uint32_t options) {
    check_number(max_width, 0);
    constexpr uint32_t known = uint32_t{KHAOZ_TEXT_BREAK_LONG_WORDS} | KHAOZ_TEXT_BREAK_KEEP_SPACES |
                               KHAOZ_TEXT_BREAK_ELLIPSIS | KHAOZ_TEXT_BREAK_NO_WRAP;
    if ((options & ~known) != 0 || align > KHAOZ_TEXT_ALIGN_RIGHT)
        throw refused{KHAOZ_TEXT_REASON_FLAGS};
    return {max_width, align, options};
}

constexpr uint32_t flags_to_break = uint32_t{KHAOZ_TEXT_NO_KERNING} | KHAOZ_TEXT_EQUAL_FIGURES;

khaoz_text_break_result break_lines(const font& face, const khaoz_text_break_desc& desc,
                                    std::span<khaoz_text_line> lines) {
    check_style(desc.style, flags_to_break);
    const auto limits = checked_limits(desc.max_width, desc.align, desc.options);
    check_text(desc.text, desc.unit_count);
    if (desc.start > desc.unit_count)
        throw refused{KHAOZ_TEXT_REASON_RANGE};
    if (lines.empty())
        throw refused{KHAOZ_TEXT_REASON_COUNT};

    text_piece whole{&face, desc.style, desc.unit_count};
    whole.style.flags |= limits.style_flags();
    const line_breaker breaker{{{desc.text, desc.unit_count}, {&whole, 1}}, limits};
    khaoz_text_break_result result{0, desc.start, 0};
    for (khaoz_text_line& output : lines) {
        const auto line = breaker.read(result.next, &output == &lines.back());
        if (!line) {
            result.next = KHAOZ_TEXT_END;
            break;
        }
        output = {static_cast<uint32_t>(line->start), static_cast<uint32_t>(line->end - line->start),
                  whole.style.flags | (line->shortened ? uint32_t{KHAOZ_TEXT_ELLIPSIS} : 0), limits.indent(line->width),
                  line->width};
        ++result.line_count;
        result.width = std::max(result.width, line->width);
        result.next = line->next == text_line::no_next ? KHAOZ_TEXT_END : static_cast<uint32_t>(line->next);
        if (result.next == KHAOZ_TEXT_END)
            break;
    }
    return result;
}

// The checked pieces of a paragraph with their fonts.
class opened_pieces {
  public:
    opened_pieces(std::span<const uint16_t> text, std::span<const khaoz_text_piece> pieces, const line_limits& limits,
                  khaoz_text_refusal& details)
        : text_(text) {
        fonts_.reserve(pieces.size());
        pieces_.reserve(pieces.size());
        reaches_.reserve(pieces.size());
        size_t start = 0;
        for (const khaoz_text_piece& piece : pieces) {
            details.piece = static_cast<uint32_t>(&piece - pieces.data());
            details.font = piece.font;
            check_number(piece.height, 0);
            if (piece.unit_count > text.size() - start)
                throw refused{KHAOZ_TEXT_REASON_COUNT};
            if (piece.font == 0)
                add_gap(piece, start);
            else
                add_text(piece, start + piece.unit_count, limits.style_flags());
            start += piece.unit_count;
        }
        details.piece = KHAOZ_TEXT_END;
        details.font = 0;
        if (start != text.size())
            throw refused{KHAOZ_TEXT_REASON_COUNT};
        for (size_t index = 0; index < pieces.size(); ++index)
            if (pieces[index].font == 0)
                reaches_[index] = reach_of_gap(pieces, index);
    }

    [[nodiscard]] paragraph_text paragraph() const noexcept { return {{text_, pieces_}, reaches_}; }

  private:
    void add_gap(const khaoz_text_piece& piece, size_t start) {
        check_number(piece.gap_width, 0);
        check_number(piece.gap_shift, -KHAOZ_TEXT_MAX_NUMBER);
        // Any other unit could be a space, and a line would break inside the gap.
        if (piece.unit_count != 1 || text_[start] != KHAOZ_TEXT_GAP)
            throw refused{KHAOZ_TEXT_REASON_GAP};
        pieces_.push_back({nullptr, {}, start + 1, piece.gap_width});
        reaches_.emplace_back();
    }

    void add_text(const khaoz_text_piece& piece, size_t end, uint32_t more_flags) {
        check_style(piece.style, flags_to_break);
        const auto& face = fonts_.emplace_back(fonts().get(piece.font));
        text_piece& added = pieces_.emplace_back(face.get(), piece.style, end);
        added.style.flags |= more_flags;
        reaches_.push_back(reach_of_text(face->metrics(piece.style.size), piece.height));
    }

    [[nodiscard]] piece_reach reach_of_gap(std::span<const khaoz_text_piece> pieces, size_t index) const {
        const khaoz_text_piece& gap = pieces[index];
        const size_t beside = pieced_text{text_, pieces_}.text_beside(index);
        const float capitals =
            beside == pieced_text::no_piece ? 0 : pieces_[beside].face->capital_height(pieces_[beside].style.size);
        const float above = capitals / 2 + gap.height / 2 - gap.gap_shift;
        return {above, gap.height - above};
    }

    std::span<const uint16_t> text_;
    std::vector<std::shared_ptr<const font>> fonts_;
    std::vector<text_piece> pieces_;
    std::vector<piece_reach> reaches_;
};

} // namespace

khaoz_status KHAOZ_CALL khaoz_text_font_create(const khaoz_text_font_desc* desc, khaoz_text_font_token* font_token,
                                               khaoz_text_refusal* refusal) {
    if (font_token)
        *font_token = 0;
    return call(0, refusal, [&] {
        if (!font_token || !desc || desc->size != sizeof(*desc) || desc->version != KHAOZ_TEXT_DESCRIPTOR_VERSION)
            throw refused{KHAOZ_TEXT_REASON_DESCRIPTOR};
        if (desc->byte_count > KHAOZ_TEXT_MAX_FONT_BYTES || (desc->byte_count != 0 && !desc->bytes))
            throw refused{KHAOZ_TEXT_REASON_COUNT};
        const std::span file{desc->bytes, static_cast<size_t>(desc->byte_count)};
        *font_token = fonts().add(std::make_shared<const font>(file));
    });
}

khaoz_status KHAOZ_CALL khaoz_text_font_destroy(khaoz_text_font_token font_token, khaoz_text_refusal* refusal) {
    return call(font_token, refusal, [&] { fonts().close(font_token); });
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
khaoz_status KHAOZ_CALL khaoz_text_font_metrics(khaoz_text_font_token font_token, float size,
                                                khaoz_text_metrics* metrics, khaoz_text_refusal* refusal) {
    return call(font_token, refusal, [&] {
        const auto face = fonts().get(font_token);
        if (!metrics)
            throw refused{KHAOZ_TEXT_REASON_DESCRIPTOR};
        check_number(size, 0);
        *metrics = face->metrics(size);
    });
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
khaoz_status KHAOZ_CALL khaoz_text_font_glyph_bounds(khaoz_text_font_token font_token, uint32_t scalar,
                                                     khaoz_text_glyph_bounds* bounds, khaoz_text_refusal* refusal) {
    return call(font_token, refusal, [&] {
        const auto face = fonts().get(font_token);
        if (!bounds)
            throw refused{KHAOZ_TEXT_REASON_DESCRIPTOR};
        if (scalar > 0x10ffff || (scalar >= 0xd800 && scalar <= 0xdfff))
            throw refused{KHAOZ_TEXT_REASON_RANGE};
        const auto& outlines = face->outlines();
        const auto box = outlines.unit_box(outlines.find(static_cast<char32_t>(scalar)));
        const float units = face->scale(1);
        *bounds = {static_cast<float>(box.left) * units, static_cast<float>(box.top) * units,
                   static_cast<float>(box.right) * units, static_cast<float>(box.bottom) * units};
    });
}

khaoz_status KHAOZ_CALL khaoz_text_measure(khaoz_text_font_token font_token, const khaoz_text_style* style,
                                           const uint16_t* text, uint32_t unit_count, float* width,
                                           khaoz_text_refusal* refusal) {
    return call(font_token, refusal, [&] {
        const auto face = fonts().get(font_token);
        if (!style || !width)
            throw refused{KHAOZ_TEXT_REASON_DESCRIPTOR};
        check_style(*style, uint32_t{KHAOZ_TEXT_NO_KERNING} | KHAOZ_TEXT_EQUAL_FIGURES | KHAOZ_TEXT_COLLAPSE_SPACES |
                                KHAOZ_TEXT_ELLIPSIS);
        check_text(text, unit_count);
        *width = measure(*face, *style, {text, unit_count});
    });
}

khaoz_status KHAOZ_CALL khaoz_text_break(khaoz_text_font_token font_token, const khaoz_text_break_desc* desc,
                                         khaoz_text_line* lines, uint32_t line_capacity,
                                         khaoz_text_break_result* result, khaoz_text_refusal* refusal) {
    return call(font_token, refusal, [&] {
        const auto face = fonts().get(font_token);
        if (!result || !desc || desc->size != sizeof(*desc) || desc->version != KHAOZ_TEXT_DESCRIPTOR_VERSION)
            throw refused{KHAOZ_TEXT_REASON_DESCRIPTOR};
        *result = break_lines(*face, *desc, {lines, lines ? line_capacity : 0});
    });
}

khaoz_status KHAOZ_CALL khaoz_text_break_pieces(const khaoz_text_paragraph_desc* desc, khaoz_text_paragraph_line* lines,
                                                uint32_t line_capacity, khaoz_text_run* runs, uint32_t run_capacity,
                                                khaoz_text_paragraph_result* result, khaoz_text_refusal* refusal) {
    return call_with_details(refusal, [&](khaoz_text_refusal& details) {
        if (!result || !desc || desc->size != sizeof(*desc) || desc->version != KHAOZ_TEXT_DESCRIPTOR_VERSION)
            throw refused{KHAOZ_TEXT_REASON_DESCRIPTOR};
        const auto limits = checked_limits(desc->max_width, desc->align, desc->options);
        check_text(desc->text, desc->unit_count);
        if (desc->start > desc->unit_count)
            throw refused{KHAOZ_TEXT_REASON_RANGE};
        if (line_capacity == 0 || !lines || !runs || desc->piece_count > KHAOZ_TEXT_MAX_PIECES ||
            (desc->piece_count != 0 && !desc->pieces))
            throw refused{KHAOZ_TEXT_REASON_COUNT};
        const opened_pieces pieces{{desc->text, desc->unit_count}, {desc->pieces, desc->piece_count}, limits, details};
        *result = set_lines(pieces.paragraph(), limits, desc->start, {{lines, line_capacity}, {runs, run_capacity}});
    });
}
