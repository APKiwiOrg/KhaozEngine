#include "font_refusal.hpp"
#include "font_registry.hpp"
#include "line_breaker.hpp"
#include "pen.hpp"

#include "abi/abi_guard.hpp"
#include "common/fp_scope.hpp"

#include <algorithm>
#include <cmath>
#include <memory>
#include <new>
#include <span>

namespace {

using namespace khaoz::render::text;

template <class Body> khaoz_status call(khaoz_text_font_token font, khaoz_text_refusal* refusal, const Body& body) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        khaoz_text_refusal details{KHAOZ_TEXT_REASON_NONE, 0, font};
        khaoz_status status = KHAOZ_OK;
        try {
            const khaoz::fp::FpScope scope;
            body();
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

void check_break(const khaoz_text_break_desc& desc) {
    check_style(desc.style, uint32_t{KHAOZ_TEXT_NO_KERNING} | KHAOZ_TEXT_EQUAL_FIGURES);
    check_number(desc.max_width, 0);
    constexpr uint32_t options = uint32_t{KHAOZ_TEXT_BREAK_LONG_WORDS} | KHAOZ_TEXT_BREAK_KEEP_SPACES |
                                 KHAOZ_TEXT_BREAK_ELLIPSIS | KHAOZ_TEXT_BREAK_NO_WRAP;
    if ((desc.options & ~options) != 0 || desc.align > KHAOZ_TEXT_ALIGN_RIGHT)
        throw refused{KHAOZ_TEXT_REASON_FLAGS};
    check_text(desc.text, desc.unit_count);
    if (desc.start > desc.unit_count)
        throw refused{KHAOZ_TEXT_REASON_RANGE};
}

float indent(const khaoz_text_break_desc& desc, float width) {
    switch (desc.align) {
    case KHAOZ_TEXT_ALIGN_CENTER:
        return (desc.max_width - width) * 0.5F;
    case KHAOZ_TEXT_ALIGN_RIGHT:
        return desc.max_width - width;
    default:
        return 0;
    }
}

khaoz_text_break_result break_lines(const font& face, const khaoz_text_break_desc& desc,
                                    std::span<khaoz_text_line> lines) {
    const line_breaker breaker{face, desc};
    khaoz_text_break_result result{0, desc.start, 0};
    for (khaoz_text_line& output : lines) {
        const auto line = breaker.read(result.next, &output == &lines.back());
        if (!line) {
            result.next = KHAOZ_TEXT_END;
            break;
        }
        output = {static_cast<uint32_t>(line->start), static_cast<uint32_t>(line->end - line->start), line->flags,
                  indent(desc, line->width), line->width};
        ++result.line_count;
        result.width = std::max(result.width, line->width);
        result.next = line->next == text_line::no_next ? KHAOZ_TEXT_END : static_cast<uint32_t>(line->next);
        if (result.next == KHAOZ_TEXT_END)
            break;
    }
    return result;
}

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
        check_break(*desc);
        if (line_capacity == 0 || !lines)
            throw refused{KHAOZ_TEXT_REASON_COUNT};
        *result = break_lines(*face, *desc, {lines, line_capacity});
    });
}
